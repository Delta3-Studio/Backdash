using System.Buffers;
using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using Backdash.Core;
using Backdash.Network;
using Backdash.Options;
using Backdash.Serialization;
using Backdash.Synchronizing.Input;
using Backdash.Synchronizing.Input.Confirmed;
using Backdash.Synchronizing.Random;
using Backdash.Synchronizing.State;

namespace Backdash.Backends;

sealed class SyncTestSession<TInput> : INetcodeSession<TInput>
    where TInput : unmanaged
{
    readonly record struct SavedFrameBytes(
        Frame Frame,
        Checksum Checksum,
        byte[] State,
        int StateSize,
        GameInput<ConfirmedInputs<TInput>> Inputs
    )
    {
        public GameInput<TInput> GetInput(NetcodePlayer player) => new(Inputs.Data.Inputs[player.Index], Frame);
    };

    sealed class PlayerInputState
    {
        public GameInput<TInput> Current = new();
        public GameInput<TInput> Last = new();
    }

    readonly Synchronizer<TInput> synchronizer;
    readonly TaskCompletionSource tsc = new();
    readonly Logger logger;
    readonly HashSet<NetcodePlayer> addedSpectators = [];
    readonly Dictionary<NetcodePlayer, PlayerInputState> addedPlayers = [];
    readonly Dictionary<Guid, NetcodePlayer> allPlayers = [];
    readonly Queue<SavedFrameBytes> savedFrames = [];
    readonly SynchronizedInput<TInput>[] syncInputBuffer = new SynchronizedInput<TInput>[Max.NumberOfPlayers];
    readonly TInput[] inputBuffer = new TInput[Max.NumberOfPlayers];
    readonly FrameSpan checkDistance;
    readonly bool throwError;
    readonly IStateDesyncHandler? mismatchHandler;
    readonly IStateStringParser stateParser;
    readonly IInputGenerator<TInput>? inputGenerator;
    readonly IDeterministicRandom<TInput> random;
    readonly EndiannessNumberSerializer numberSerializer;
    readonly bool logStateOnDesync;

    INetcodeSessionHandler callbacks;
    bool running;
    Task backGroundJobTask = Task.CompletedTask;
    Frame lastVerified = Frame.Zero;

    readonly IReadOnlySet<NetcodePlayer> localPlayerFallback = new HashSet<NetcodePlayer>
    {
        new(0, PlayerType.Local),
    }.ToFrozenSet();

    readonly NetcodeOptions options;

    public bool IsInRollback { get; private set; }

    public SyncTestSession(
        SyncTestOptions<TInput> syncTestOptions,
        NetcodeOptions options,
        SessionServices<TInput> services
    )
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(syncTestOptions);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(syncTestOptions.CheckDistanceFrames);

        // rolling back N frames needs the state from N frames ago still in the store:
        // increase PredictionFrames or SaveStateCount for a larger check distance
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(
            syncTestOptions.CheckDistanceFrames, options.TotalSavedFramesAllowed);

        this.options = options;
        checkDistance = new(syncTestOptions.CheckDistanceFrames);
        logStateOnDesync = syncTestOptions.LogStateOnDesync;
        throwError = syncTestOptions.ThrowOnDesync;
        logger = services.Logger;
        random = services.DeterministicRandom;
        inputGenerator = syncTestOptions.InputProvider;
        mismatchHandler = syncTestOptions.DesyncHandler;
        callbacks = services.SessionHandler;

        stateParser = syncTestOptions.StateStringParser ?? new DefaultStateStringParser();

        switch (stateParser)
        {
            case JsonStateStringParser jsonParser:
                jsonParser.SetLogger(logger);
                break;
            case JsonTypeInfoStateStringParser jsonTypeParser:
                jsonTypeParser.SetLogger(logger);
                break;
        }

        synchronizer = new(
            options, logger,
            addedPlayers.Keys,
            services.StateStore,
            services.ChecksumProvider,
            services.ChecksumStore,
            new(options.NumberOfPlayers),
            services.InputComparer
        )
        {
            Callbacks = callbacks,
        };

        numberSerializer = synchronizer.NumberSerializer;
    }

    public void Dispose() => tsc.TrySetResult();

    public async ValueTask DisposeAsync()
    {
        Dispose();
        await WaitUntilFinish();
    }

    public int NumberOfPlayers => Math.Max(addedPlayers.Count, 1);
    public int NumberOfSpectators => addedSpectators.Count;
    public int LocalPort => 0;
    public double MaxPing => 0.0;
    public INetcodeRandom Random => random;
    public INetcodeSessionHandler GetHandler() => callbacks;
    public Frame CurrentFrame => synchronizer.CurrentFrame;
    public SessionMode Mode => SessionMode.SyncTest;
    public FrameSpan FramesBehind => synchronizer.FramesBehind;
    public FrameSpan RollbackFrames => synchronizer.RollbackFrames;
    public FrameSpan DynamicFrameDelay => FrameSpan.Zero;
    public int TargetFrameRate => options.FrameRate;
    public Endianness StateSerializationEndianness => synchronizer.SerializationEndianness;
    public Endianness InputSerializationEndianness => options.Protocol.NetworkSerializationEndianness;
    public ReadOnlySpan<SynchronizedInput<TInput>> CurrentSynchronizedInputs => syncInputBuffer;
    public ReadOnlySpan<TInput> CurrentInputs => inputBuffer;
    public SavedState GetSavedState() => synchronizer.Store.Last();
    public SavedState? GetSavedState(Frame frame) => synchronizer.Store.Get(frame);

    public IReadOnlySet<NetcodePlayer> GetPlayers() =>
        addedPlayers.Count is 0 ? localPlayerFallback : addedPlayers.Keys.ToHashSet();

    public IReadOnlySet<NetcodePlayer> GetSpectators() => addedSpectators;
    public NetcodePlayer? GetPlayer(Guid id) => allPlayers.GetValueOrDefault(id);
    public void DisconnectPlayer(NetcodePlayer player) { }

    public void Start(CancellationToken stoppingToken = default)
    {
        if (!running)
        {
            callbacks.OnSessionStart();
            running = true;
        }

        backGroundJobTask = tsc.Task.WaitAsync(stoppingToken);
    }

    public async ValueTask WaitUntilFinish(CancellationToken stoppingToken = default)
    {
        tsc.TrySetResult();
        await backGroundJobTask.WaitAsync(stoppingToken).ConfigureAwait(false);
    }

    public void WriteLog(LogLevel level, string message) => logger.Write(level, message);
    public void WriteLog(string message, Exception? error = null) => logger.Write(message, error);

    public ResultCode AddPlayer(NetcodePlayer player)
    {
        var result = player.Type switch
        {
            PlayerType.Local => AddLocalPlayer(player),
            PlayerType.Spectator => AddSpectator(player),
            PlayerType.Remote => ResultCode.NotSupported,
            _ => throw new ArgumentOutOfRangeException(nameof(player)),
        };

        return result;
    }

    public ResultCode AddLocalPlayer(NetcodePlayer player)
    {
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
        if (!addedPlayers.TryAdd(player, new()))
        {
            player.SetQueue(-1);
            return ResultCode.DuplicatedPlayer;
        }

        allPlayers.Add(player.Id, player);
        return ResultCode.Ok;
    }

    public ResultCode AddSpectator(NetcodePlayer player)
    {
        if (!player.IsSpectator())
            return ResultCode.InvalidNetcodePlayer;

        if (addedSpectators.Count >= Max.NumberOfSpectators)
            return ResultCode.TooManyPlayers;

        if (allPlayers.ContainsKey(player.Id))
            return ResultCode.DuplicatedPlayer;

        player.SetQueue(addedSpectators.Count);
        if (!addedSpectators.Add(player))
        {
            player.SetQueue(-1);
            return ResultCode.DuplicatedPlayer;
        }

        allPlayers.Add(player.Id, player);

        return ResultCode.Ok;
    }

    public PlayerConnectionStatus GetPlayerStatus(NetcodePlayer player)
    {
        if (addedPlayers.ContainsKey(player) || addedSpectators.Contains(player))
            return player.IsLocal() ? PlayerConnectionStatus.Local : PlayerConnectionStatus.Connected;
        return PlayerConnectionStatus.Unknown;
    }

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

        if (!addedPlayers.TryGetValue(player, out var playerInput))
            return ResultCode.InvalidNetcodePlayer;

        var testInput = localInput;

        if (inputGenerator is not null)
            testInput = inputGenerator.Next();

        playerInput.Current.Frame = synchronizer.CurrentFrame;
        playerInput.Current.Data = testInput;
        return ResultCode.Ok;
    }

    public void BeginFrame()
    {
        logger.Write(LogLevel.Trace, $"Beginning of frame ({synchronizer.CurrentFrame.Number})...");
        synchronizer.UpdateRollbackFrameCounter();
    }

    public ResultCode SynchronizeInputs()
    {
        if (synchronizer.CurrentFrame.Number is 0 && !IsInRollback)
            synchronizer.SaveCurrentFrame();

        foreach (var (player, input) in addedPlayers)
        {
            if (IsInRollback && savedFrames.Count > 0)
                input.Last = savedFrames.Peek().GetInput(player);
            else
                input.Last = input.Current;

            inputBuffer[player.Index] = input.Last.Data;
            syncInputBuffer[player.Index] = new(input.Last.Data, false);
        }

        random.UpdateSeed(CurrentFrame, inputBuffer, extraSeedState);
        return ResultCode.Ok;
    }

    uint extraSeedState;

    public void SetRandomSeed(uint seed, uint extraState = 0) => extraSeedState = unchecked(seed + extraState);

    public bool LoadFrame(Frame frame)
    {
        if (frame.Number < 0) return false;
        return synchronizer.TryLoadFrame(frame);
    }

    public void LoadSnapshot(StateSnapshot snapshot)
    {
        if (snapshot.State is []) return;

        // intentionally rewrites the caller's snapshot frame (same as LocalSession):
        // a snapshot from the "future" is moved into the past
        if (snapshot.Frame > CurrentFrame || snapshot.Frame < Frame.Zero)
            snapshot.Frame = Frame.Max(CurrentFrame.Previous(), Frame.Zero);

        var frame = snapshot.Frame;

        // the snapshot becomes the only saved state, so the next check rolls back to it
        var store = synchronizer.Store;
        store.Clear();
        ref var state = ref store.Next();
        state.Frame = frame;
        state.Checksum = snapshot.Checksum;
        state.GameState.Write(snapshot.State);
        store.Advance();

        synchronizer.ApplyState(frame, snapshot.State);

        while (savedFrames.TryDequeue(out var saved))
            ArrayPool<byte>.Shared.Return(saved.State);

        lastVerified = frame;
    }

    public void AdvanceFrame()
    {
        logger.Write(LogLevel.Trace, $"End of frame ({synchronizer.CurrentFrame.Number})...");

        synchronizer.IncrementFrame();

        GameInput<ConfirmedInputs<TInput>> lastInputs = new(synchronizer.CurrentFrame);
        lastInputs.Data.Count = (byte)addedPlayers.Count;

        foreach (var (player, input) in addedPlayers)
        {
            input.Current.Erase();
            lastInputs.Data.Inputs[player.Index] = input.Last.Data;
        }

        if (IsInRollback) return;

        // Hold onto the current frame in our queue of saved states.
        // We'll need the checksum later to verify that our replay of the same frame got the same results.
        var lastSaved = synchronizer.Store.Last();
        var stateBytes = ArrayPool<byte>.Shared.Rent(lastSaved.GameState.WrittenCount);
        lastSaved.GameState.WrittenSpan.CopyTo(stateBytes);

        var frame = synchronizer.CurrentFrame;
        savedFrames.Enqueue(new(
            Frame: frame,
            Inputs: lastInputs,
            State: stateBytes,
            StateSize: lastSaved.GameState.WrittenCount,
            Checksum: lastSaved.Checksum
        ));

        if (frame - lastVerified < checkDistance)
            return;

        // We've gone far enough ahead and should now start replaying frames.
        // Load the last verified frame and set the rollback flag to true.
        synchronizer.LoadFrame(lastVerified);

        IsInRollback = true;
        callbacks.BeginRollback(CurrentFrame);
        while (savedFrames.Count > 0)
        {
            callbacks.AdvanceFrame();

            // Verify that the checksum of this frame is the same as the one in our list.
            var current = savedFrames.Dequeue();

            try
            {
                if (current.Frame != synchronizer.CurrentFrame)
                {
                    var message = $"Frame number {current.Frame.Number} does not match saved frame number {frame}";
                    logger.Write(LogLevel.Error, message);
                    if (throwError)
                        throw new NetcodeException(message);
                }

                var last = synchronizer.Store.Last();
                if (current.Checksum != last.Checksum)
                    HandleDesync(frame, current, last);
                else
                    logger.Write(LogLevel.Trace,
                        $"Checksum #{last.Checksum} for frame {current.Frame.Number} matches");
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(current.State);
            }
        }

        lastVerified = frame;
        IsInRollback = false;
        callbacks.EndRollback(CurrentFrame);
    }

    void HandleDesync(Frame frame, SavedFrameBytes current, SavedState previous)
    {
        const LogLevel level = LogLevel.Error;
        var message =
            $"Checksum for frame {frame} does NOT match: (#{previous.Checksum} != #{current.Checksum})\n";
        logger.Write(LogLevel.Error, message);


        var currentOffset = 0;
        var currentBytes = current.State.AsSpan(0, current.StateSize);
        BinaryBufferReader currentReader = new(currentBytes, ref currentOffset, numberSerializer);
        var currentObject = callbacks.CreateState(current.Frame, ref currentReader);
        var currentBody = stateParser.GetStateString(current.Frame, in currentReader, currentObject);
        LogSaveState(level, "CURRENT", currentBody, current.Checksum, current.Frame, current.Inputs.Frame.Number);

        var lastOffset = 0;
        BinaryBufferReader previousReader = new(previous.GameState.WrittenSpan, ref lastOffset, numberSerializer);
        var previousObject = callbacks.CreateState(current.Frame, ref previousReader);
        var previousBody = stateParser.GetStateString(current.Frame, in previousReader, previousObject);
        LogSaveState(level, "LAST", previousBody, previous.Checksum, previous.Frame);

        if (mismatchHandler is not null)
        {
            (currentOffset, lastOffset) = (0, 0);
            mismatchHandler.Handle(
                this,
                new(previousBody, in previousReader, previous.Checksum, previousObject),
                new(currentBody, in currentReader, current.Checksum, currentObject)
            );
        }

        if (throwError) throw new NetcodeException(message);
    }

    void LogSaveState(LogLevel level,
        string description, string body,
        Checksum checksum, Frame frame,
        object? extra = null
    )
    {
        if (!logStateOnDesync) return;
        logger.Write(level, $"=> SAVED [{description}] (Frame {frame}{(extra is not null ? $" / {extra}" : "")})");
        logger.Write(level, $"== START STATE #{checksum} ==");
        LogText(level, body);
        logger.Write(level, $"== END STATE #{checksum} ==\n");
    }

    void LogText(LogLevel level, string text)
    {
        if (level is LogLevel.None || string.IsNullOrEmpty(text)) return;

        var jsonChunks =
            text
                .Split(Environment.NewLine)
                .SelectMany(p => p
                    .Chunk(LogStringBuffer.Capacity / 2)
                    .Select(x => new string(x)));

        foreach (var chunk in jsonChunks)
            logger.Write(level, chunk);
    }

    public void SetFrameDelay(NetcodePlayer player, int delayInFrames)
    {
        ThrowIf.NotInRange(player.Index, 0, addedPlayers.Count);
        ArgumentOutOfRangeException.ThrowIfNegative(delayInFrames);
        synchronizer.SetFixedFrameDelay(player, delayInFrames);
    }

    public void SetFrameDelay(int delayInFrames)
    {
        foreach (var (player, _) in addedPlayers)
            SetFrameDelay(player, delayInFrames);
    }

    [MemberNotNull(nameof(callbacks))]
    public void SetHandler(INetcodeSessionHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        callbacks = handler;
        synchronizer.Callbacks = handler;
    }
}
