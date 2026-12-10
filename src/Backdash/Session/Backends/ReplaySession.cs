using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using Backdash.Core;
using Backdash.Network;
using Backdash.Options;
using Backdash.Serialization;
using Backdash.Synchronizing;
using Backdash.Synchronizing.Input.Confirmed;
using Backdash.Synchronizing.Random;
using Backdash.Synchronizing.State;

namespace Backdash.Backends;

sealed class ReplaySession<TInput> : INetcodeSession<TInput> where TInput : unmanaged
{
    readonly Logger logger;
    readonly FrozenSet<NetcodePlayer> fakePlayers;
    readonly FrozenDictionary<Guid, NetcodePlayer> playerMap;
    INetcodeSessionHandler callbacks;
    bool isSynchronizing = true;
    SynchronizedInput<TInput>[] syncInputBuffer = [];
    TInput[] inputBuffer = [];

    bool disposed;
    bool closed;

    readonly IReadOnlyList<ConfirmedInputs<TInput>> inputList;
    readonly IStateStore stateStore;
    readonly IChecksumProvider checksumProvider;
    readonly IDeterministicRandom<TInput> random;
    readonly EndiannessNumberSerializer numberSerializer;

    public Frame CurrentFrame { get; private set; } = Frame.Zero;
    public Endianness InputSerializationEndianness { get; }
    public Endianness StateSerializationEndianness { get; }
    public int TargetFrameRate { get; }
    public SessionReplayControl ReplayController { get; }

    public ReplaySession(
        SessionReplayOptions<TInput> replayOptions,
        NetcodeOptions options,
        SessionServices<TInput> services
    )
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(replayOptions);
        ArgumentNullException.ThrowIfNull(services);

        ReplayController = replayOptions.ReplayController ?? new();
        logger = services.Logger;
        stateStore = services.StateStore;
        checksumProvider = services.ChecksumProvider;
        random = services.DeterministicRandom;
        NumberOfPlayers = options.NumberOfPlayers;
        TargetFrameRate = options.FrameRate;
        InputSerializationEndianness = options.Protocol.NetworkSerializationEndianness;
        StateSerializationEndianness = options.GetStateSerializationEndianness();
        numberSerializer = EndiannessSerializer.Get(StateSerializationEndianness);
        callbacks = services.SessionHandler;

        fakePlayers = Enumerable.Range(0, NumberOfPlayers)
            .Select(x => new NetcodePlayer((sbyte)x, PlayerType.Remote))
            .ToFrozenSet();
        playerMap = fakePlayers.ToFrozenDictionary(x => x.Id, x => x);

        var maxSavedFrames = Math.Max(ReplayController.MaxBackwardFrames.Frames, options.TotalSavedFramesAllowed);
        stateStore.Initialize(maxSavedFrames);

        InputContext<TInput> inputContext = new(
            options, services.InputSerializer,
            new ConfirmedInputsSerializer<TInput>(services.InputSerializer),
            in numberSerializer
        );

        if (replayOptions.InputProvider is { } provider)
            using (provider)
                inputList = provider.GetInputs(inputContext);
        else
            inputList = [];

        ReplayController.LastInputFrame = Frame.Nat(inputList.Count - 1);
    }

    public void Dispose()
    {
        if (Interlocked.CompareExchange(ref disposed, true, false))
            return;
        Close();
        logger.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        Dispose();
        await WaitUntilFinish();
    }

    public void Close()
    {
        if (closed) return;
        closed = true;
        logger.Write(LogLevel.Information, "Shutting down connections");
        callbacks.OnSessionClose();
    }

    public FrameSpan RollbackFrames => FrameSpan.Zero;
    public FrameSpan DynamicFrameDelay => FrameSpan.Zero;
    public FrameSpan FramesBehind => FrameSpan.Zero;
    public bool IsInRollback => false;
    public SavedState GetSavedState() => stateStore.Last();
    public SavedState? GetSavedState(Frame frame) => stateStore.Get(frame);

    public int NumberOfSpectators => 0;
    public int NumberOfPlayers { get; private set; }
    public int LocalPort => 0;
    public double MaxPing => 0.0;

    public INetcodeRandom Random => random;
    public INetcodeSessionHandler GetHandler() => callbacks;
    public SessionMode Mode => SessionMode.Replay;
    public void DisconnectPlayer(NetcodePlayer player) { }
    public ResultCode AddLocalInput(NetcodePlayer player, in TInput localInput) => ResultCode.Ok;
    public IReadOnlySet<NetcodePlayer> GetPlayers() => fakePlayers;
    public IReadOnlySet<NetcodePlayer> GetSpectators() => FrozenSet<NetcodePlayer>.Empty;
    public NetcodePlayer? GetPlayer(Guid id) => playerMap.GetValueOrDefault(id);

    public ReadOnlySpan<SynchronizedInput<TInput>> CurrentSynchronizedInputs => syncInputBuffer;
    public ReadOnlySpan<TInput> CurrentInputs => inputBuffer;

    public void BeginFrame() { }

    public void AdvanceFrame()
    {
        if (ReplayController.IsPaused)
            return;

        var wasCompleted = CurrentFrame >= inputList.Count;

        if (ReplayController.IsBackward)
        {
            LoadFrame(CurrentFrame.Previous());
        }
        else
        {
            CurrentFrame++;
            SaveCurrentFrame();
        }

        if (!wasCompleted && CurrentFrame >= inputList.Count)
            callbacks.OnReplayCompleted();

        CurrentFrame = Frame.Clamp(CurrentFrame, 0, inputList.Count);
        logger.Write(LogLevel.Debug, $"[End Frame {CurrentFrame}]");
    }

    public PlayerConnectionStatus GetPlayerStatus(NetcodePlayer player) => PlayerConnectionStatus.Connected;

    public void WriteLog(LogLevel level, string message) => logger.Write(level, message);
    public void WriteLog(string message, Exception? error = null) => logger.Write(message, error);

    public ResultCode AddPlayer(NetcodePlayer player) => ResultCode.NotSupported;

    public bool UpdateNetworkStats(NetcodePlayer player)
    {
        player.NetworkStats.Valid = false;
        return false;
    }

    public void SetFrameDelay(NetcodePlayer player, int delayInFrames) { }
    public void SetFrameDelay(int delayInFrames) { }

    public void Start(CancellationToken stoppingToken = default)
    {
        callbacks.OnSessionStart();
        isSynchronizing = false;
    }

    public ValueTask WaitUntilFinish(CancellationToken stoppingToken = default) => ValueTask.CompletedTask;

    [MemberNotNull(nameof(callbacks))]
    public void SetHandler(INetcodeSessionHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        callbacks = handler;
    }

    public ResultCode SynchronizeInputs()
    {
        if (isSynchronizing || ReplayController.IsPaused)
            return ResultCode.NotSynchronized;

        if (CurrentFrame.Number >= inputList.Count)
            return ResultCode.InputDropped;

        var confirmed = inputList[CurrentFrame.Number];

        if (confirmed.Count is 0 && CurrentFrame == Frame.Zero)
            return ResultCode.NotSynchronized;

        ThrowIf.Assert(confirmed.Count > 0);
        NumberOfPlayers = confirmed.Count;

        if (syncInputBuffer.Length != NumberOfPlayers)
        {
            Array.Resize(ref syncInputBuffer, NumberOfPlayers);
            Array.Resize(ref inputBuffer, syncInputBuffer.Length);
        }

        for (var i = 0; i < NumberOfPlayers; i++)
        {
            syncInputBuffer[i] = new(confirmed.Inputs[i], false);
            inputBuffer[i] = confirmed.Inputs[i];
        }

        random.UpdateSeed(CurrentFrame, inputBuffer, extraSeedState);
        return ResultCode.Ok;
    }

    uint extraSeedState;
    public void SetRandomSeed(uint seed, uint extraState = 0) => extraSeedState = unchecked(seed + extraState);

    void SaveCurrentFrame()
    {
        var currentFrame = CurrentFrame;
        ref var nextState = ref stateStore.Next();

        BinaryBufferWriter writer = new(nextState.GameState, numberSerializer);
        callbacks.SaveState(currentFrame, ref writer);
        nextState.Frame = currentFrame;
        nextState.Checksum = checksumProvider.Compute(nextState.GameState.WrittenSpan);

        stateStore.Advance();
        logger.Write(LogLevel.Trace, $"replay: saved frame {nextState.Frame} (checksum: {nextState.Checksum})");
    }

    public bool LoadFrame(Frame frame)
    {
        if (frame.Number < 0) return false;

        if (frame.Number == CurrentFrame.Number)
        {
            logger.Write(LogLevel.Trace, "Skipping NOP.");
            return true;
        }

        if (!stateStore.TryLoad(frame, out var savedFrame))
        {
            ReplayController.IsBackward = false;
            ReplayController.Pause();
            return false;
        }

        logger.Write(LogLevel.Trace,
            $"Loading replay frame {savedFrame.Frame} (checksum: {savedFrame.Checksum})");
        var offset = 0;
        BinaryBufferReader reader = new(savedFrame.GameState.WrittenSpan, ref offset, numberSerializer);
        callbacks.LoadState(frame, ref reader);
        CurrentFrame = savedFrame.Frame;
        return true;
    }

    public void LoadSnapshot(StateSnapshot snapshot)
    {
        // intentionally rewrites the caller's snapshot frame (same as LocalSession):
        // a snapshot from the "future" is moved into the past
        if (snapshot.Frame > CurrentFrame || snapshot.Frame < Frame.Zero)
            snapshot.Frame = Frame.Max(CurrentFrame.Previous(), Frame.Zero);

        CurrentFrame = snapshot.Frame;

        var offset = 0;
        BinaryBufferReader reader = new(snapshot.State, ref offset, numberSerializer);
        callbacks.LoadState(CurrentFrame, ref reader);
    }
}
