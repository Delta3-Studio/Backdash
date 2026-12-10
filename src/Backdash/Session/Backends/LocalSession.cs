using System.Buffers;
using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Backdash.Core;
using Backdash.Network;
using Backdash.Options;
using Backdash.Serialization;
using Backdash.Synchronizing.Input;
using Backdash.Synchronizing.Input.Confirmed;
using Backdash.Synchronizing.Random;
using Backdash.Synchronizing.State;

namespace Backdash.Backends;

sealed class LocalSession<TInput> : INetcodeSession<TInput> where TInput : unmanaged
{
    readonly TaskCompletionSource tsc = new();
    readonly Logger logger;
    readonly HashSet<NetcodePlayer> addedPlayers = new(Max.NumberOfPlayers);
    readonly Dictionary<Guid, NetcodePlayer> allPlayers = [];
    readonly IInputListener<TInput>? inputListener;
    readonly MemoryInputListener<TInput>? savedInputs;
    readonly InputContext<TInput> inputContext;

    InputQueue<TInput>[] inputQueues = [];
    SynchronizedInput<TInput>[] syncInputBuffer = [];
    TInput[] inputBuffer = [];

    readonly IStateStore stateStore;
    readonly IChecksumProvider checksumProvider;
    readonly IDeterministicRandom<TInput> random;
    readonly EndiannessNumberSerializer numberSerializer;
    readonly EqualityComparer<TInput> comparer;
    readonly NetcodeOptions options;

    bool running;
    bool disposed;

    INetcodeSessionHandler callbacks;
    Task backGroundJobTask = Task.CompletedTask;

    public Frame CurrentFrame { get; private set; } = Frame.Zero;
    public Endianness StateSerializationEndianness { get; }

    public LocalSession(
        NetcodeOptions options,
        SessionServices<TInput> services
    )
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);

        stateStore = services.StateStore;
        checksumProvider = services.ChecksumProvider;
        random = services.DeterministicRandom;
        logger = services.Logger;
        StateSerializationEndianness = options.GetStateSerializationEndianness();
        numberSerializer = EndiannessSerializer.Get(StateSerializationEndianness);
        callbacks = services.SessionHandler;
        comparer = services.InputComparer;
        stateStore.Initialize(options.TotalSavedFramesAllowed);

        var inputSerializer = services.InputSerializer;
        var inputGroupSerializer = new ConfirmedInputsSerializer<TInput>(inputSerializer);
        inputContext = new(options, inputSerializer, inputGroupSerializer, in numberSerializer);

        inputListener = services.InputListener;
        savedInputs = inputListener as MemoryInputListener<TInput>;
        if (options.SaveConfirmedInputHistory && savedInputs is null)
            inputListener = savedInputs = new(inputListener, options.ConfirmedInputHistoryCapacity);

        this.options = options;
    }

    void Close()
    {
        callbacks.OnSessionClose();
        inputListener?.OnSessionClose();
    }

    void DisposeInternal()
    {
        if (Interlocked.CompareExchange(ref disposed, true, false)) return;
        Close();
        inputListener?.Dispose();
    }

    public void Dispose()
    {
        DisposeInternal();
        tsc.TrySetResult();
    }

    public async ValueTask DisposeAsync()
    {
        DisposeInternal();
        await WaitUntilFinish();
    }

    public int NumberOfPlayers => Math.Max(addedPlayers.Count, 1);
    public int NumberOfSpectators => 0;
    public int LocalPort => 0;
    public double MaxPing => 0.0;
    public int TargetFrameRate => options.FrameRate;
    public INetcodeRandom Random => random;
    public INetcodeSessionHandler GetHandler() => callbacks;
    public ReadOnlySpan<SynchronizedInput<TInput>> CurrentSynchronizedInputs => syncInputBuffer;
    public ReadOnlySpan<TInput> CurrentInputs => inputBuffer;
    public Endianness InputSerializationEndianness => options.Protocol.NetworkSerializationEndianness;
    public SessionMode Mode => SessionMode.Local;
    public FrameSpan FramesBehind => FrameSpan.Zero;
    public FrameSpan RollbackFrames => FrameSpan.Zero;
    public FrameSpan DynamicFrameDelay => FrameSpan.Zero;
    public bool IsInRollback => false;
    public SavedState GetSavedState() => stateStore.Last();
    public SavedState? GetSavedState(Frame frame) => stateStore.Get(frame);

    public IReadOnlySet<NetcodePlayer> GetPlayers() => addedPlayers;

    public IReadOnlySet<NetcodePlayer> GetSpectators() => FrozenSet<NetcodePlayer>.Empty;

    public NetcodePlayer? GetPlayer(Guid id) => allPlayers.GetValueOrDefault(id);
    public void DisconnectPlayer(NetcodePlayer player) { }

    public void Start(CancellationToken stoppingToken = default)
    {
        if (running) return;
        running = true;
        callbacks.OnSessionStart();
        inputListener?.OnSessionStart(inputContext);
        backGroundJobTask = tsc.Task.WaitAsync(stoppingToken);
    }

    public async ValueTask WaitUntilFinish(CancellationToken stoppingToken = default)
    {
        tsc.TrySetResult();
        await backGroundJobTask.WaitAsync(stoppingToken).ConfigureAwait(false);
    }

    public void WriteLog(LogLevel level, string message) => logger.Write(level, message);
    public void WriteLog(string message, Exception? error = null) => logger.Write(message, error);

    public ResultCode AddPlayer(NetcodePlayer player) =>
        player.Type switch
        {
            PlayerType.Local => AddLocalPlayer(player),
            PlayerType.Spectator or PlayerType.Remote => ResultCode.NotSupported,
            _ => throw new ArgumentOutOfRangeException(nameof(player)),
        };

    public ResultCode AddLocalPlayer(NetcodePlayer player)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (!player.IsLocal())
            return ResultCode.InvalidNetcodePlayer;

        if (allPlayers.ContainsKey(player.Id))
            return ResultCode.DuplicatedPlayer;

        if (addedPlayers.Count >= options.NumberOfPlayers)
            return ResultCode.TooManyPlayers;

        // check identity before mutating: the same instance may already be registered
        if (allPlayers.ContainsKey(player.Id))
            return ResultCode.DuplicatedPlayer;

        player.SetQueue(addedPlayers.Count);
        if (!addedPlayers.Add(player))
        {
            player.SetQueue(-1);
            return ResultCode.DuplicatedPlayer;
        }

        allPlayers.Add(player.Id, player);

        IncrementInputBufferSize();

        inputQueues[player.Index] = new(player.Index, options.InputQueueLength, logger, comparer)
        {
            LocalFrameDelay = options.InputDelayFrames,
        };
        return ResultCode.Ok;
    }

    void IncrementInputBufferSize()
    {
        var newSize = syncInputBuffer.Length + 1;
        Array.Resize(ref syncInputBuffer, newSize);
        Array.Resize(ref inputBuffer, newSize);
        Array.Resize(ref inputQueues, newSize);
    }

    public PlayerConnectionStatus GetPlayerStatus(NetcodePlayer player) =>
        addedPlayers.Contains(player) ? PlayerConnectionStatus.Local : PlayerConnectionStatus.Unknown;

    public bool UpdateNetworkStats(NetcodePlayer player)
    {
        var info = player.NetworkStats;
        info.Valid = false;
        return false;
    }

    public ResultCode AddLocalInput(NetcodePlayer player, in TInput localInput)
    {
        if (!running)
            return ResultCode.NotSynchronized;

        if (player.Type is not PlayerType.Local)
            return ResultCode.InvalidNetcodePlayer;

        if (!IsPlayerKnown(player))
            return ResultCode.PlayerOutOfRange;

        GameInput<TInput> gameInput = new(localInput, CurrentFrame);
        inputQueues[player.Index].AddInput(ref gameInput);

        return ResultCode.Ok;
    }

    bool IsPlayerKnown(NetcodePlayer player) =>
        player.Index >= 0 && addedPlayers.Contains(player);

    public void BeginFrame() => logger.Write(LogLevel.Trace, $"Beginning of frame({CurrentFrame.Number})");

    public ResultCode SynchronizeInputs()
    {
        for (var i = 0; i < inputQueues.Length; i++)
        {
            inputQueues[i].GetInput(CurrentFrame, out var input);
            inputBuffer[i] = input.Data;
            syncInputBuffer[i] = new(input.Data, false);
        }

        random.UpdateSeed(CurrentFrame, inputBuffer, extraSeedState);
        return ResultCode.Ok;
    }

    uint extraSeedState;
    public void SetRandomSeed(uint seed, uint extraState = 0) => extraSeedState = unchecked(seed + extraState);

    public void AdvanceFrame()
    {
        SyncListeners();
        CurrentFrame++;
        SaveCurrentFrame();
        Array.Clear(inputBuffer);
        Array.Clear(syncInputBuffer);
        logger.Write(LogLevel.Trace, $"End of frame({CurrentFrame.Number})");
    }

    void SyncListeners()
    {
        if (inputListener is null) return;
        ConfirmedInputs<TInput> confirmed = new(inputBuffer);
        inputListener.OnConfirmed(CurrentFrame, in confirmed);
    }

    public bool LoadFrame(Frame frame)
    {
        if (frame.IsNull)
        {
            ResetInputQueues();
            return false;
        }

        if (frame.Number < 1) return false;

        if (frame.Number == CurrentFrame.Number)
        {
            logger.Write(LogLevel.Trace, "Skipping NOP.");
            return true;
        }

        if (!stateStore.TryLoad(frame, out var savedFrame))
            return false;

        ThrowIf.Assert(savedFrame.Frame == frame);
        LoadState(savedFrame);
        return true;
    }

    public void LoadSnapshot(StateSnapshot snapshot)
    {
        // intentionally rewrites the caller's snapshot frame: a snapshot from the "future" is moved into the past,
        // so reloading the same snapshot later always rewinds to the same (already loaded) frame
        if (snapshot.Frame > CurrentFrame || snapshot.Frame < Frame.Zero)
            snapshot.Frame = Frame.Max(CurrentFrame.Previous(), Frame.Zero);

        stateStore.Clear();
        ref var state = ref stateStore.Next();
        state.Frame = snapshot.Frame;
        state.Checksum = snapshot.Checksum;
        state.GameState.Write(snapshot.State);
        stateStore.Advance();
        LoadState(state);
    }

    void LoadState(SavedState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var frame = state.Frame;
        // inputs of frames >= the loaded one will be confirmed again on the next AdvanceFrame calls
        savedInputs?.DropFrom(frame);
        DiscardInputsAfter(frame);

        var offset = 0;
        BinaryBufferReader reader = new(state.GameState.WrittenSpan, ref offset, numberSerializer);
        callbacks.LoadState(frame, ref reader);
        CurrentFrame = frame;
    }

    void DiscardInputsAfter(Frame frame)
    {
        var prevFrame = frame.Previous();
        ref var current = ref MemoryMarshal.GetReference(inputQueues.AsSpan());
        ref var limit = ref Unsafe.Add(ref current, inputQueues.Length);
        while (Unsafe.IsAddressLessThan(ref current, ref limit))
        {
            current.DiscardInputsAfter(in prevFrame);
            current = ref Unsafe.Add(ref current, 1)!;
        }
    }

    void ResetInputQueues()
    {
        CurrentFrame = Frame.Zero;
        stateStore.Clear();
        savedInputs?.Clear();
        ref var current = ref MemoryMarshal.GetReference(inputQueues.AsSpan());
        ref var limit = ref Unsafe.Add(ref current, inputQueues.Length);
        while (Unsafe.IsAddressLessThan(ref current, ref limit))
        {
            current.Reset();
            current = ref Unsafe.Add(ref current, 1)!;
        }
    }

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

    public void SetFrameDelay(NetcodePlayer player, int delayInFrames)
    {
        ThrowIf.NotInRange(player.Index, 0, addedPlayers.Count);
        if (!player.IsLocal()) return;
        delayInFrames = Math.Max(delayInFrames, 0);
        inputQueues[player.Index].LocalFrameDelay = delayInFrames;
        player.InputDelay = player.InputFixedDelay = new(delayInFrames);
    }

    public void SetFrameDelay(int delayInFrames)
    {
        foreach (var player in addedPlayers)
            SetFrameDelay(player, delayInFrames);
    }

    [MemberNotNull(nameof(callbacks))]
    public void SetHandler(INetcodeSessionHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        callbacks = handler;
    }

    public IInputCollection<TInput>? GetSavedInputs() => savedInputs;
}
