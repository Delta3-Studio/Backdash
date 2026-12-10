using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Backdash.Core;
using Backdash.Network;
using Backdash.Network.Messages;
using Backdash.Options;
using Backdash.Serialization;
using Backdash.Synchronizing.Input.Confirmed;
using Backdash.Synchronizing.State;

namespace Backdash.Synchronizing.Input;

sealed class Synchronizer<TInput> where TInput : unmanaged
{
    readonly NetcodeOptions options;
    readonly Logger logger;
    readonly IReadOnlyCollection<NetcodePlayer> players;
    readonly IChecksumProvider checksumProvider;
    readonly ChecksumStore checksumStore;
    readonly ConnectionsState localConnections;
    readonly EqualityComparer<TInput> inputComparer;
    readonly List<InputQueue<TInput>> inputQueues;
    readonly List<GameInput<TInput>> lastLocalInputPadding;
    public required INetcodeSessionHandler Callbacks { get; internal set; }
    Frame currentFrame = Frame.Zero;
    Frame lastConfirmedFrame = Frame.Zero;
    bool reachedPredictionBarrier;

    int NumberOfPlayers
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => players.Count;
    }

    public Synchronizer(
        NetcodeOptions options,
        Logger logger,
        IReadOnlyCollection<NetcodePlayer> players,
        IStateStore stateStore,
        IChecksumProvider checksumProvider,
        ChecksumStore checksumStore,
        ConnectionsState localConnections,
        EqualityComparer<TInput>? inputComparer = null
    )
    {
        this.options = options;
        this.logger = logger;
        this.players = players;
        this.checksumProvider = checksumProvider;
        this.localConnections = localConnections;
        this.inputComparer = inputComparer ?? EqualityComparer<TInput>.Default;
        this.checksumStore = checksumStore;
        lastLocalInputPadding = new(options.InputQueueLength / 2);
        inputQueues = new(2);
        Store = stateStore;
        SerializationEndianness = options.GetStateSerializationEndianness();
        NumberSerializer = EndiannessSerializer.Get(SerializationEndianness);
        var saveBufferSize = options.TotalSavedFramesAllowed;
        stateStore.Initialize(saveBufferSize);
    }

    float rollbackFrameCounter;

    public bool InRollback { get; private set; }
    public IStateStore Store { get; }
    public Endianness SerializationEndianness { get; }
    public EndiannessNumberSerializer NumberSerializer { get; }
    public Frame CurrentFrame => currentFrame;
    public FrameSpan FramesBehind => new(currentFrame.Number - lastConfirmedFrame.Number);
    public FrameSpan RollbackFrames => new((int)Math.Round(rollbackFrameCounter));
    public ReadOnlySpan<GameInput<TInput>> LastLocalInputPadding => lastLocalInputPadding.AsSpan();

    public void AddQueue(NetcodePlayer player)
    {
        player.InputDelay = player.InputFixedDelay =
            (FrameSpan)(player.IsLocal() ? Math.Max(options.InputDelayFrames, 0) : 0);

        inputQueues.Add(
            new(player.Index, options.InputQueueLength, logger, inputComparer)
            {
                LocalFrameDelay = player.InputFixedDelay.Frames,
            }
        );
    }

    public void SetLastConfirmedFrame(Frame frame)
    {
        lastConfirmedFrame = frame;
        checksumStore.SetLastConfirmedFrame(frame);
        if (lastConfirmedFrame.Number <= 0)
            return;

        var discardUntil = frame.Previous();
        var span = CollectionsMarshal.AsSpan(inputQueues);
        ref var current = ref MemoryMarshal.GetReference(span);
        ref var limit = ref Unsafe.Add(ref current, span.Length);
        while (Unsafe.IsAddressLessThan(ref current, ref limit))
        {
            current.DiscardConfirmedFrames(discardUntil);
            current = ref Unsafe.Add(ref current, 1)!;
        }
    }

    void AddInput(NetcodePlayer player, ref GameInput<TInput> input, List<GameInput<TInput>>? paddingInputs = null) =>
        inputQueues[player.Index].AddInput(ref input, paddingInputs);

    public bool AddLocalInput(NetcodePlayer player, ref GameInput<TInput> input)
    {
        if (currentFrame.Number >= options.PredictionFrames && FramesBehind.Frames >= options.PredictionFrames)
        {
            logger.Write(reachedPredictionBarrier ? LogLevel.Information : LogLevel.Warning,
                $"Rejecting input for frame {currentFrame.Number} from emulator: reached prediction barrier");

            reachedPredictionBarrier = true;
            return false;
        }

        reachedPredictionBarrier = false;
        if (currentFrame.Number is 0)
            SaveCurrentFrame();

        logger.Write(LogLevel.Trace, $"Sending non-delayed local frame {currentFrame.Number} to player {player}");

        input.Frame = currentFrame;
        lastLocalInputPadding.Clear();
        AddInput(player, ref input, lastLocalInputPadding);
        return true;
    }

    public void AddRemoteInput(NetcodePlayer player, GameInput<TInput> input) => AddInput(player, ref input);

    public bool GetConfirmedInputGroup(
        Frame frame,
        ref GameInput<ConfirmedInputs<TInput>> confirmed,
        bool defaultIfDisconnected = false
    )
    {
        confirmed.Data.Count = (byte)NumberOfPlayers;
        confirmed.Frame = frame;
        GameInput<TInput> current = new();

        for (var playerNumber = 0; playerNumber < NumberOfPlayers; playerNumber++)
        {
            // same as SynchronizeInputs: a disconnected player input is the default value
            if (defaultIfDisconnected && localConnections[playerNumber].IsDisconnected(frame))
            {
                confirmed.Data.Inputs[playerNumber] = default;
                continue;
            }

            if (!GetConfirmedInput(frame, playerNumber, ref current))
                return false;

            confirmed.Data.Inputs[playerNumber] = current.Data;
        }

        return true;
    }

    public bool GetConfirmedInput(Frame frame, int playerNumber, ref GameInput<TInput> confirmed)
    {
        if (localConnections[playerNumber].IsDisconnected(frame))
            return false;

        confirmed.Frame = frame;
        return inputQueues[playerNumber].GetConfirmedInput(in frame, ref confirmed);
    }

    public void SynchronizeInputs(Span<SynchronizedInput<TInput>> syncOutput, Span<TInput> output)
    {
        ThrowIf.Assert(syncOutput.Length >= NumberOfPlayers);
        syncOutput.Clear();

        ReadOnlySpan<ConnectStatus> connections = localConnections;
        var queues = CollectionsMarshal.AsSpan(inputQueues);

        for (var i = 0; i < NumberOfPlayers; i++)
        {
            if (connections[i].IsDisconnected(currentFrame))
            {
                syncOutput[i] = new(default, true);
                output[i] = default;
            }
            else
            {
                queues[i].GetInput(currentFrame, out var input);
                syncOutput[i] = new(input.Data, false);
                output[i] = input.Data;
            }
        }
    }

    public void CheckSimulation()
    {
        if (!CheckSimulationConsistency(out var seekTo))
            AdjustSimulation(seekTo);
    }

    public void IncrementFrame()
    {
        currentFrame++;
        SaveCurrentFrame();
    }

    public void UpdateRollbackFrameCounter() =>
        rollbackFrameCounter = Math.Max(0,
            ((1f - options.RollbackFramesSmoothFactor) * rollbackFrameCounter) +
            (options.RollbackFramesSmoothFactor * FramesBehind.Frames)
        );

    public void AdjustSimulation(Frame seekTo)
    {
        var localCurrentFrame = currentFrame;
        var rollbackCount = currentFrame.Number - seekTo.Number;
        logger.Write(LogLevel.Debug, $"Catching up. rolling back {rollbackCount} frames");
        InRollback = true;
        Callbacks.BeginRollback(currentFrame);

        // Flush our input queue and load the last frame.
        LoadFrame(seekTo);
        ThrowIf.Assert(currentFrame.Number == seekTo.Number);

        // Advance frame by frame (stuffing notifications back to the master).
        ResetPrediction(currentFrame);
        for (var i = 0; i < rollbackCount; i++)
        {
            logger.Write(LogLevel.Debug, $"[Begin Frame {currentFrame}](rollback)");
            Callbacks.AdvanceFrame();
        }

        ThrowIf.Assert(currentFrame == localCurrentFrame);
        InRollback = false;
        Callbacks.EndRollback(currentFrame);
    }

    public bool TryLoadFrame(Frame frame)
    {
        // find the frame in question
        if (frame.Number == currentFrame.Number)
        {
            logger.Write(LogLevel.Trace, "Skipping NOP");
            return true;
        }

        if (!Store.TryLoad(frame, out var savedFrame))
            return false;

        logger.Write(LogLevel.Information,
            $"* Loading frame info {savedFrame.Frame} (checksum: {savedFrame.Checksum})");

        ApplyState(savedFrame.Frame, savedFrame.GameState.WrittenSpan);
        return true;
    }

    public void ApplyState(Frame frame, ReadOnlySpan<byte> state)
    {
        var offset = 0;
        BinaryBufferReader reader = new(state, ref offset, NumberSerializer);
        Callbacks.LoadState(frame, ref reader);

        // Reset frame count and the head of the state ring-buffer to point in
        // advance of the current frame (as if we had just finished executing it).
        currentFrame = frame;
    }

    public void LoadFrame(Frame frame)
    {
        if (!TryLoadFrame(frame))
            throw new NetcodeException($"Save state not found for frame {frame.Number}");
    }

    public void SaveCurrentFrame()
    {
        ref var nextState = ref Store.Next();

        BinaryBufferWriter writer = new(nextState.GameState, NumberSerializer);
        Callbacks.SaveState(currentFrame, ref writer);
        nextState.Frame = currentFrame;
        nextState.Checksum = checksumProvider.Compute(nextState.GameState.WrittenSpan);
        checksumStore.Add(nextState.Frame, nextState.Checksum);

        Store.Advance();
        logger.Write(LogLevel.Trace, $"sync: saved frame {nextState.Frame} (checksum: {nextState.Checksum})");
    }

    bool CheckSimulationConsistency(out Frame seekTo)
    {
        var firstIncorrect = Frame.Null;

        var span = CollectionsMarshal.AsSpan(inputQueues);
        ref var current = ref MemoryMarshal.GetReference(span);
        ref var limit = ref Unsafe.Add(ref current, span.Length);
        while (Unsafe.IsAddressLessThan(ref current, ref limit))
        {
            var incorrect = current.FirstIncorrectFrame;
            if (incorrect.IsNull || (!firstIncorrect.IsNull && incorrect.Number >= firstIncorrect.Number))
            {
                current = ref Unsafe.Add(ref current, 1)!;
                continue;
            }

            logger.Write(LogLevel.Information,
                $"Incorrect frame {incorrect.Number} reported by queue {current.QueueId}");
            firstIncorrect = incorrect;

            current = ref Unsafe.Add(ref current, 1)!;
        }

        if (firstIncorrect.IsNull)
        {
            logger.Write(LogLevel.Trace, "Prediction OK, proceeding");
            seekTo = default;
            return true;
        }

        seekTo = firstIncorrect;
        return false;
    }

    void SetInputDelayFrames(NetcodePlayer player, int delay)
    {
        inputQueues[player.Index].LocalFrameDelay = delay;
        player.InputDelay = new(delay);
    }

    public void SetFixedFrameDelay(NetcodePlayer player, int delay)
    {
        if (!player.IsLocal()) return;
        delay = Math.Max(delay, 0);
        var total = delay + player.InputDynamicDelay.Frames;
        SetInputDelayFrames(player, total);
        player.InputFixedDelay = new(delay);
    }

    public void SetDynamicFrameDelay(NetcodePlayer player, int delay)
    {
        if (!player.IsLocal()) return;
        delay = Math.Max(delay, 0);
        var total = delay + player.InputFixedDelay.Frames;
        SetInputDelayFrames(player, total);
        player.InputDynamicDelay = new(delay);
    }

    void ResetPrediction(Frame frameNumber)
    {
        var span = CollectionsMarshal.AsSpan(inputQueues);
        ref var current = ref MemoryMarshal.GetReference(span);
        ref var limit = ref Unsafe.Add(ref current, span.Length);
        while (Unsafe.IsAddressLessThan(ref current, ref limit))
        {
            current.ResetPrediction(in frameNumber);
            current = ref Unsafe.Add(ref current, 1)!;
        }
    }
}
