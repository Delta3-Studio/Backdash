using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Backdash.Core;
using Backdash.Network;
using Backdash.Network.Client;
using Backdash.Network.Messages;
using Backdash.Network.Protocol;
using Backdash.Network.Protocol.Comm;
using Backdash.Options;
using Backdash.Serialization;
using Backdash.Synchronizing.Input;
using Backdash.Synchronizing.Input.Confirmed;
using Backdash.Synchronizing.Random;
using Backdash.Synchronizing.State;

namespace Backdash.Backends;

sealed class RemoteSession<TInput> : INetcodeSession<TInput> where TInput : unmanaged
{
    readonly NetcodeOptions options;
    readonly Logger logger;
    readonly PeerClient<ProtocolMessage> udp;
    readonly Synchronizer<TInput> synchronizer;
    readonly NetcodeJobManager jobManager;
    readonly PeerConnectionFactory peerConnectionFactory;
    readonly IDeterministicRandom<TInput> random;
    readonly ProtocolCombinedInputsEventPublisher<TInput> peerCombinedInputsEventPublisher;
    readonly PeerObserverGroup<ProtocolMessage> peerObservers;
    readonly ProtocolInputEventQueue<TInput> peerInputEventQueue;

    readonly ConnectionsState localConnections;
    readonly List<PeerConnection<TInput>?> endpoints;
    readonly List<PeerConnection<ConfirmedInputs<TInput>>> spectators;

    readonly HashSet<NetcodePlayer> addedPlayers = [];
    readonly HashSet<NetcodePlayer> addedSpectators = [];
    readonly Dictionary<Guid, NetcodePlayer> allPlayers = [];

    readonly IBinarySerializer<TInput> inputSerializer;
    readonly IBinarySerializer<ConfirmedInputs<TInput>> inputGroupSerializer;
    readonly EqualityComparer<TInput> inputComparer;
    readonly EqualityComparer<ConfirmedInputs<TInput>> confirmedInputComparer;
    readonly IInputListener<TInput>? inputListener;
    readonly MemoryInputListener<TInput>? savedInputs;
    readonly InputContext<TInput> inputContext;
    readonly ProtocolNetworkEventQueue networkEventQueue;
    readonly PluginManager plugins;

    bool isSynchronizing = true;
    int nextSyncInterval;
    FrameSpan currentDynamicFrameDelay;
    readonly Frame[] nextSpectatorFrames = new Frame[Max.NumberOfSpectators];
    Frame nextListenerFrame = Frame.Zero;
    INetcodeSessionHandler callbacks;
    SynchronizedInput<TInput>[] syncInputBuffer = [];
    TInput[] inputBuffer = [];
    Task backgroundJobTask = Task.CompletedTask;
    uint extraSeedState;
    readonly ushort syncNumber;
    bool started;
    bool disposed;
    bool closed;

    public int TargetFrameRate { get; }
    public double MaxPing { get; private set; }

    public RemoteSession(
        NetcodeOptions options,
        SessionServices<TInput> services
    )
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.LocalPort);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.FrameRate);

        this.options = options;
        TargetFrameRate = this.options.FrameRate;
        jobManager = services.JobManager;
        logger = services.Logger;
        inputListener = services.InputListener;
        random = services.DeterministicRandom;
        plugins = services.PluginManager;

        inputComparer = services.InputComparer;
        confirmedInputComparer = ConfirmedInputComparer<TInput>.Create(services.InputComparer);

        inputSerializer = services.InputSerializer;
        inputGroupSerializer = new ConfirmedInputsSerializer<TInput>(inputSerializer);

        peerInputEventQueue = new();
        networkEventQueue = new();
        syncNumber = services.Random.SyncNumber();
        peerCombinedInputsEventPublisher = new(peerInputEventQueue);
        localConnections = new(Max.NumberOfPlayers);
        endpoints = new(Max.NumberOfPlayers);
        spectators = [];
        peerObservers = new();
        callbacks = services.SessionHandler;

        savedInputs = inputListener as MemoryInputListener<TInput>;
        if (this.options.SaveConfirmedInputHistory && savedInputs is null)
            inputListener = savedInputs = new(inputListener, this.options.ConfirmedInputHistoryCapacity);

        udp = services.PeerClientFactory.CreateClient(options.LocalPort, peerObservers);

        peerConnectionFactory = new(
            networkEventQueue,
            services.Random,
            logger,
            udp,
            this.options.Protocol,
            this.options.TimeSync,
            services.ChecksumStore
        );

        synchronizer = new(
            this.options,
            logger,
            addedPlayers,
            services.StateStore,
            services.ChecksumProvider,
            services.ChecksumStore,
            localConnections,
            inputComparer
        )
        {
            Callbacks = callbacks,
        };

        inputContext = new(this.options, inputSerializer, inputGroupSerializer, synchronizer.NumberSerializer);
        ConfigureJobs(services);
    }

    void ConfigureJobs(SessionServices<TInput> services)
    {
        jobManager.Register(udp);

        // ReSharper disable once SuspiciousTypeConversion.Global
        if (udp.Socket is INetcodeJob socketJob)
            jobManager.Register(socketJob);

        foreach (var job in services.Jobs)
            jobManager.Register(job);
    }

    public void Dispose()
    {
        if (Interlocked.CompareExchange(ref disposed, true, false))
            return;
        Close();
        udp.Dispose();
        DisposeInternal();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.CompareExchange(ref disposed, true, false))
            return;
        Close();
        await udp.DisposeAsync();
        DisposeInternal();
        await WaitUntilFinish();
    }

    void DisposeInternal()
    {
        plugins.Dispose();
        logger.Dispose();
        jobManager.Dispose();
        networkEventQueue.Dispose();
        inputListener?.Dispose();
    }

    void Close()
    {
        if (closed) return;
        closed = true;

        logger.Write(LogLevel.Information, "Shutting down connections");

        plugins.OnClose(this);

        foreach (var endpoint in endpoints)
        {
            if (endpoint is null) continue;
            plugins.OnEndpointClosed(this, endpoint.Address, endpoint.Player);
            endpoint.Dispose();
        }

        foreach (var spectator in spectators)
        {
            plugins.OnEndpointClosed(this, spectator.Address, spectator.Player);
            spectator.Dispose();
        }

        callbacks.OnSessionClose();
        inputListener?.OnSessionClose();
    }

    public INetcodeRandom Random => random;
    public Frame CurrentFrame => synchronizer.CurrentFrame;
    public FrameSpan FramesBehind => synchronizer.FramesBehind;
    public FrameSpan RollbackFrames => synchronizer.RollbackFrames;
    public FrameSpan DynamicFrameDelay => currentDynamicFrameDelay;
    public bool IsInRollback => synchronizer.InRollback;
    public SavedState GetSavedState() => synchronizer.Store.Last();
    public SavedState? GetSavedState(Frame frame) => synchronizer.Store.Get(frame);
    public int NumberOfPlayers => addedPlayers.Count;
    public int NumberOfSpectators => addedSpectators.Count;
    public int LocalPort => udp.BindPort;
    public Endianness StateSerializationEndianness => synchronizer.SerializationEndianness;
    public Endianness InputSerializationEndianness => options.Protocol.NetworkSerializationEndianness;
    public INetcodeSessionHandler GetHandler() => callbacks;
    public SessionMode Mode => SessionMode.Remote;

    public IReadOnlySet<NetcodePlayer> GetPlayers() => addedPlayers;
    public IReadOnlySet<NetcodePlayer> GetSpectators() => addedSpectators;
    public NetcodePlayer? GetPlayer(Guid id) => allPlayers.GetValueOrDefault(id);

    public bool TryGetPlayerByCustomId(int customId, [NotNullWhen(true)] out NetcodePlayer? player)
    {
        foreach (var p in addedPlayers)
        {
            if (p.CustomId != customId) continue;
            player = p;
            return true;
        }

        player = null;
        return false;
    }

    public bool TryGetPlayer(PlayerType playerType, [NotNullWhen(true)] out NetcodePlayer? player)
    {
        foreach (var p in addedPlayers)
        {
            if (p.Type != playerType) continue;
            player = p;
            return true;
        }

        player = null;
        return false;
    }

    public void Start(CancellationToken stoppingToken = default)
    {
        if (started) return;
        started = true;

        plugins.OnStart(this);
        inputListener?.OnSessionStart(inputContext);
        backgroundJobTask = jobManager.Start(options.UseBackgroundThreads, stoppingToken);
    }

    public async ValueTask WaitUntilFinish(CancellationToken stoppingToken = default)
    {
        if (!jobManager.IsRunning) return;
        jobManager.Stop(TimeSpan.Zero);
        await backgroundJobTask.WaitAsync(stoppingToken);
    }

    public void BeginFrame()
    {
        if (!isSynchronizing)
            logger.Write(LogLevel.Trace, $"[Begin Frame {synchronizer.CurrentFrame}]");

        DoSync();
    }

    public void Pump()
    {
        plugins.OnPump(this);
        udp.Socket.Update();
    }

    public void WriteLog(LogLevel level, string message) => logger.Write(level, message);
    public void WriteLog(string message, Exception? error = null) => logger.Write(message, error);

    public ResultCode AddPlayer(NetcodePlayer player)
    {
        var result = player.Type switch
        {
            PlayerType.Spectator => AddSpectator(player),
            PlayerType.Remote => AddRemotePlayer(player),
            PlayerType.Local => AddLocalPlayer(player),
            _ => throw new ArgumentOutOfRangeException(nameof(player)),
        };

        return result;
    }

    bool TryRegister(NetcodePlayer player, HashSet<NetcodePlayer> group, int index)
    {
        // check identity before mutating: the same instance may already be registered,
        // and changing its index would corrupt the hash sets it lives in
        if (allPlayers.ContainsKey(player.Id))
            return false;

        player.SetQueue(index);
        if (!group.Add(player))
        {
            player.SetQueue(-1);
            return false;
        }

        allPlayers.Add(player.Id, player);
        return true;
    }

    public ResultCode AddLocalPlayer(NetcodePlayer player)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (!player.IsLocal())
            return ResultCode.InvalidNetcodePlayer;

        if (allPlayers.ContainsKey(player.Id))
            return ResultCode.DuplicatedPlayer;

        if (addedPlayers.Count >= options.NumberOfPlayers)
            return ResultCode.TooManyPlayers;

        if (!TryRegister(player, addedPlayers, addedPlayers.Count))
            return ResultCode.DuplicatedPlayer;

        endpoints.Add(null);
        IncrementInputBufferSize();
        synchronizer.AddQueue(player);

        return ResultCode.Ok;
    }

    public ResultCode AddRemotePlayer(NetcodePlayer player)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (!player.IsRemote() || player.EndPoint is null)
            return ResultCode.InvalidNetcodePlayer;

        if (allPlayers.ContainsKey(player.Id))
            return ResultCode.DuplicatedPlayer;

        if (addedPlayers.Count >= options.NumberOfPlayers)
            return ResultCode.TooManyPlayers;

        if (!TryRegister(player, addedPlayers, addedPlayers.Count))
            return ResultCode.DuplicatedPlayer;

        var protocol = peerConnectionFactory.Create(
            new(player, player.EndPoint, localConnections, syncNumber),
            inputSerializer, peerInputEventQueue, inputComparer
        );

        peerObservers.Add(protocol.GetUdpObserver());
        endpoints.Add(protocol);
        IncrementInputBufferSize();
        synchronizer.AddQueue(player);
        logger.Write(LogLevel.Information, $"Adding {player} at {player.EndPoint}");
        protocol.Synchronize();
        isSynchronizing = true;
        plugins.OnEndpointAdded(this, player.EndPoint, player);
        return ResultCode.Ok;
    }

    public ResultCode AddSpectator(NetcodePlayer player)
    {
        ArgumentNullException.ThrowIfNull(player);
        if (!player.IsSpectator() || player.EndPoint is null)
            return ResultCode.InvalidNetcodePlayer;

        if (allPlayers.ContainsKey(player.Id) || IsDisconnectingSpectator(player))
            return ResultCode.DuplicatedPlayer;

        if (addedSpectators.Count >= Max.NumberOfSpectators)
            return ResultCode.TooManySpectators;

        // Currently, we can only add spectators before the game starts.
        if (!isSynchronizing)
            return ResultCode.AlreadySynchronized;

        // a removed spectator leaves its slot behind: reuse it, so entries and exits do not exhaust the limit
        var slot = FindFreeSpectatorSlot();
        if (slot >= Max.NumberOfSpectators) // the removed ones are still disconnecting
            return ResultCode.TooManySpectators;

        if (!TryRegister(player, addedSpectators, slot))
            return ResultCode.DuplicatedPlayer;

        var protocol = peerConnectionFactory.Create(
            new(player, player.EndPoint, localConnections, syncNumber),
            inputGroupSerializer,
            peerCombinedInputsEventPublisher,
            confirmedInputComparer
        );

        if (slot < spectators.Count)
        {
            var previous = spectators[slot];
            peerObservers.Remove(previous.GetUdpObserver());
            plugins.OnEndpointClosed(this, previous.Address, previous.Player);
            previous.Dispose();
            spectators[slot] = protocol;
        }
        else
            spectators.Add(protocol);

        nextSpectatorFrames[slot] = Frame.Zero;
        peerObservers.Add(protocol.GetUdpObserver());
        logger.Write(LogLevel.Information, $"Adding {player} at {player.EndPoint}");
        protocol.Synchronize();
        plugins.OnEndpointAdded(this, player.EndPoint, player);
        return ResultCode.Ok;
    }

    public ResultCode AddLocalInput(NetcodePlayer player, in TInput localInput)
    {
        GameInput<TInput> input = new()
        {
            Data = localInput,
        };
        if (isSynchronizing)
            return ResultCode.NotSynchronized;

        if (player.Type is not PlayerType.Local)
            return ResultCode.InvalidNetcodePlayer;

        if (!IsPlayerKnown(player))
            return ResultCode.PlayerOutOfRange;

        if (synchronizer.InRollback)
            return ResultCode.InRollback;

        if (!synchronizer.AddLocalInput(player, ref input))
            return ResultCode.PredictionThreshold;

        // Update the local connect status state to indicate that we've got a confirmed local frame for this player.
        // This must come first so it gets incorporated into the next packet we send.
        if (input.Frame.IsNull)
            return ResultCode.Ok;

        logger.Write(LogLevel.Trace,
            $"setting local connect status for local queue {player.Index} to {input.Frame}");
        localConnections[player].LastFrame = input.Frame;

        // Read possible input padding caused by frame input delay changes.
        var inputPadding = synchronizer.LastLocalInputPadding;

        // Send the input to all the remote players.
        var sent = true;
        var eps = CollectionsMarshal.AsSpan(endpoints);
        ref var currEp = ref MemoryMarshal.GetReference(eps);
        ref var limitEp = ref Unsafe.Add(ref currEp, eps.Length);
        while (Unsafe.IsAddressLessThan(ref currEp, ref limitEp))
        {
            if (currEp is not null)
            {
                var paddingOk = true;
                foreach (var paddingInput in inputPadding)
                {
                    var paddingResult = currEp.SendInput(in paddingInput);
                    if (paddingResult is SendInputResult.Ok) continue;
                    paddingOk = false;
                    logger.Write(LogLevel.Warning,
                        $"Unable to send padding input to queue {currEp.Player.Index}, {paddingResult}");
                    break;
                }

                if (!paddingOk)
                    sent = false;
                else
                {
                    var result = currEp.SendInput(in input);

                    if (result is not SendInputResult.Ok)
                    {
                        sent = false;
                        logger.Write(LogLevel.Warning,
                            $"Unable to send input to queue {currEp.Player.Index}, {result}");
                    }
                }
            }

            // always advance: a 'continue' here would spin forever on the same endpoint
            currEp = ref Unsafe.Add(ref currEp, 1)!;
        }

        if (!sent)
            return ResultCode.InputDropped;

        return ResultCode.Ok;
    }

    public bool UpdateNetworkStats(NetcodePlayer player)
    {
        var info = player.NetworkStats;

        if (isSynchronizing || player.IsLocal() || !IsPlayerKnown(player))
        {
            info.Valid = false;
            return false;
        }

        if (player.IsSpectator())
        {
            if (!OwnsSpectatorSlot(player))
            {
                info.Valid = false;
                return false;
            }

            spectators[player.Index].GetNetworkStats(ref info);
        }
        else if (endpoints[player.Index] is { } endpoint)
            endpoint.GetNetworkStats(ref info);
        else
        {
            info.Valid = false;
            return false;
        }

        info.Valid = true;
        return true;
    }

    [MemberNotNull(nameof(callbacks))]
    public void SetHandler(INetcodeSessionHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        callbacks = handler;
        synchronizer.Callbacks = handler;
    }

    void SetDynamicFrameDelay(FrameSpan amount)
    {
        currentDynamicFrameDelay = amount;
        foreach (var player in addedPlayers)
            synchronizer.SetDynamicFrameDelay(player, currentDynamicFrameDelay.Frames);
    }

    public void SetFrameDelay(NetcodePlayer player, int delayInFrames)
    {
        ThrowIf.NotInRange(player.Index, 0, addedPlayers.Count);
        ArgumentOutOfRangeException.ThrowIfNegative(delayInFrames);
        synchronizer.SetFixedFrameDelay(player, delayInFrames);
    }

    public void SetFrameDelay(int delayInFrames)
    {
        foreach (var player in addedPlayers)
            SetFrameDelay(player, delayInFrames);
    }

    public bool LoadFrame(Frame frame)
    {
        if (frame.Number < 0) return false;
        return synchronizer.TryLoadFrame(frame);
    }

    public void LoadSnapshot(StateSnapshot snapshot) =>
        throw new InvalidOperationException("Loading snapshot is not support by this session type");

    public PlayerConnectionStatus GetPlayerStatus(NetcodePlayer player)
    {
        if (!IsPlayerKnown(player)) return PlayerConnectionStatus.Unknown;
        if (player.IsLocal()) return PlayerConnectionStatus.Local;
        if (player.IsSpectator())
            return OwnsSpectatorSlot(player)
                ? spectators[player.Index].Status.ToPlayerStatus()
                : PlayerConnectionStatus.Disconnected; // removed, and its slot was given to another spectator
        var endpoint = endpoints[player.Index];
        if (endpoint?.IsRunning == true)
            return localConnections.IsConnected(player)
                ? PlayerConnectionStatus.Connected
                : PlayerConnectionStatus.Disconnected;
        return endpoint?.Status.ToPlayerStatus() ?? PlayerConnectionStatus.Unknown;
    }

    public void DisconnectPlayer(NetcodePlayer player)
    {
        if (!IsPlayerKnown(player)) return;
        if (localConnections[player].Disconnected) return;
        if (player.Type is not PlayerType.Remote) return;
        if (endpoints[player.Index] is null)
        {
            var currentFrame = synchronizer.CurrentFrame;
            logger.Write(LogLevel.Information,
                $"Disconnecting {player} at frame {localConnections[player].LastFrame} by user request.");
            for (int i = 0; i < endpoints.Count; i++)
                if (endpoints[i] is { Player: { } epPlayer })
                    DisconnectPlayerQueue(epPlayer, currentFrame);
        }
        else
        {
            logger.Write(LogLevel.Information,
                $"Disconnecting {player} at frame {localConnections[player].LastFrame} by user request.");
            DisconnectPlayerQueue(player, localConnections[player].LastFrame);
        }
    }

    public ref readonly SynchronizedInput<TInput> GetInput(NetcodePlayer player) =>
        ref syncInputBuffer[player.Index];

    public ref readonly SynchronizedInput<TInput> GetInput(int index) =>
        ref syncInputBuffer[index];

    public ReadOnlySpan<SynchronizedInput<TInput>> CurrentSynchronizedInputs => syncInputBuffer;

    public ReadOnlySpan<TInput> CurrentInputs => inputBuffer;

    public void AdvanceFrame()
    {
        logger.Write(LogLevel.Trace, $"[End Frame {synchronizer.CurrentFrame}]");
        synchronizer.IncrementFrame();

        // re-simulated frames are not real frames: only notify the frames the game advances
        if (!synchronizer.InRollback)
            plugins.OnFrameEnd(this);
    }

    public ResultCode SynchronizeInputs()
    {
        if (isSynchronizing)
            return ResultCode.NotSynchronized;
        synchronizer.SynchronizeInputs(syncInputBuffer, inputBuffer);
        random.UpdateSeed(CurrentFrame, inputBuffer, extraSeedState);
        return ResultCode.Ok;
    }

    public void SetRandomSeed(uint seed, uint extraState = 0) => extraSeedState = unchecked(seed + extraState);

    public IInputCollection<TInput>? GetSavedInputs() => savedInputs;

    bool IsPlayerKnown(NetcodePlayer player) =>
        player.Index >= 0
        && player.Index <
        player.Type switch
        {
            PlayerType.Remote => endpoints.Count,
            PlayerType.Spectator => spectators.Count,
            _ => int.MaxValue,
        };

    void IncrementInputBufferSize()
    {
        Array.Resize(ref syncInputBuffer, syncInputBuffer.Length + 1);
        Array.Resize(ref inputBuffer, syncInputBuffer.Length);
    }

    void CheckInitialSync()
    {
        if (!isSynchronizing) return;

        // Check to see if everyone is now synchronized.  If so,
        // go ahead and tell the client that we're ok to accept input.
        var endpointsSpan = CollectionsMarshal.AsSpan(endpoints);
        var endpointsOk = true;
        MaxPing = 0;

        for (var i = 0; i < endpointsSpan.Length; i++)
        {
            if (endpointsSpan[i] is not { } ep)
                continue;

            MaxPing = Math.Max(MaxPing, ep.Ping);
            if (!ep.IsRunning && localConnections.IsConnected(ep.Player))
                endpointsOk = false;
        }

        if (!endpointsOk)
            return;

        var spectatorsSpan = CollectionsMarshal.AsSpan(spectators);
        for (var i = 0; i < spectatorsSpan.Length; i++)
            if (spectatorsSpan[i] is { IsRunning: false, Status: not ProtocolStatus.Disconnected })
                return;

        for (var i = 0; i < endpointsSpan.Length; i++) endpointsSpan[i]?.Start();
        for (var i = 0; i < spectatorsSpan.Length; i++) spectatorsSpan[i].Start();

        isSynchronizing = false;
        callbacks.OnSessionStart();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    Span<PeerConnection<TInput>?> UpdateEndpoints()
    {
        var span = CollectionsMarshal.AsSpan(endpoints);
        ref var curr = ref MemoryMarshal.GetReference(span);
        ref var limit = ref Unsafe.Add(ref curr, span.Length);
        while (Unsafe.IsAddressLessThan(ref curr, ref limit))
        {
            curr?.Update();
            curr = ref Unsafe.Add(ref curr, 1)!;
        }

        return span;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    Span<PeerConnection<ConfirmedInputs<TInput>>> UpdateSpectators()
    {
        var span = CollectionsMarshal.AsSpan(spectators);
        ref var curr = ref MemoryMarshal.GetReference(span);
        ref var limit = ref Unsafe.Add(ref curr, span.Length);
        while (Unsafe.IsAddressLessThan(ref curr, ref limit))
        {
            curr.Update();
            curr = ref Unsafe.Add(ref curr, 1)!;
        }

        return span;
    }

    void DoSync()
    {
        plugins.OnFrameBegin(this, isSynchronizing);
        udp.Socket.Update();
        synchronizer.UpdateRollbackFrameCounter();
        ConsumeProtocolNetworkEvents();
        jobManager.ThrowIfError();

        if (synchronizer.InRollback) return;
        ConsumeProtocolInputEvents();

        var eps = UpdateEndpoints();
        var specs = UpdateSpectators();
        if (isSynchronizing || closed) return;
        synchronizer.CheckSimulation();

        // notify all of our endpoints of their local frame number for their next connection quality report
        int i;
        MaxPing = 0.0;
        var currentFrame = synchronizer.CurrentFrame;
        for (i = 0; i < eps.Length; i++)
        {
            if (eps[i] is not { } endpoint) continue;
            endpoint.SetLocalFrameNumber(currentFrame, TargetFrameRate);
            MaxPing = Math.Max(MaxPing, endpoint.Ping);
        }

        var minConfirmedFrame = NumberOfPlayers <= 2 ? MinimumFrame2Players() : MinimumFrameNPlayers();
        ThrowIf.Assert(minConfirmedFrame != Frame.MaxValue);
        logger.Write(LogLevel.Trace, $"last confirmed frame in p2p backend is {minConfirmedFrame}");

        if (minConfirmedFrame >= Frame.Zero)
        {
            SyncSpectators(in minConfirmedFrame, specs);
            SyncListeners(minConfirmedFrame);

            logger.Write(LogLevel.Trace, $"setting confirmed frame in sync to {minConfirmedFrame}");
            synchronizer.SetLastConfirmedFrame(minConfirmedFrame);
        }

        if (options.DynamicFrameDelayEnabled)
        {
            if (MaxPing > 0)
            {
                var newDelay = (FrameSpan)Math.Min((int)(MaxPing / options.DynamicFrameDelayPing),
                    options.MaxDynamicFrameDelay);
                if (newDelay != currentDynamicFrameDelay)
                    SetDynamicFrameDelay(newDelay);
            }
            else if (currentDynamicFrameDelay.IsPositive)
                SetDynamicFrameDelay(FrameSpan.Zero);
        }

        // send time sync notifications if now is the proper time
        if (currentFrame.Number <= nextSyncInterval)
            return;

        var interval = 0;
        for (i = 0; i < eps.Length; i++)
            if (eps[i] is { } endpoint)
                interval = Math.Max(interval, endpoint.GetRecommendWaitFrames());

        if (interval <= 0) return;
        callbacks.TimeSync(new(interval));
        nextSyncInterval = currentFrame.Number + options.SynchronizationInterval;
    }

    void SyncListeners(Frame minConfirmedFrame)
    {
        if (inputListener is null) return;

        GameInput<ConfirmedInputs<TInput>> confirmed = new(nextListenerFrame);
        while (nextListenerFrame <= minConfirmedFrame)
        {
            // disconnected players are filled with default inputs, so the listener never stalls on a disconnection
            if (!synchronizer.GetConfirmedInputGroup(nextListenerFrame, ref confirmed, defaultIfDisconnected: true))
                break;

            logger.Write(LogLevel.Trace, $"pushing frame {nextListenerFrame} to listener");
            inputListener.OnConfirmed(in confirmed.Frame, in confirmed.Data);

            nextListenerFrame++;
        }
    }

    void SyncSpectators(in Frame minConfirmedFrame, Span<PeerConnection<ConfirmedInputs<TInput>>> specs)
    {
        if (NumberOfSpectators <= 0) return;

        GameInput<ConfirmedInputs<TInput>> confirmed = new();
        for (var s = 0; s < specs.Length; s++)
        {
            var spectator = specs[s];
            if (!spectator.IsRunning) continue;

            // each spectator has its own position: one that is slow to ack must not lose frames
            ref var nextFrame = ref nextSpectatorFrames[s];
            if (minConfirmedFrame.Number - nextFrame.Number >= options.InputQueueLength)
            {
                // the inputs it needs were already overwritten in the input queues: it can not catch up
                logger.Write(LogLevel.Warning,
                    $"{spectator.Player} is too far behind (frame {nextFrame.Number}), disconnecting");
                RemoveSpectator(spectator.Player);
                continue;
            }

            while (nextFrame <= minConfirmedFrame)
            {
                if (!synchronizer.GetConfirmedInputGroup(nextFrame, ref confirmed))
                    break;

                // queue full (not acking yet): send the same frame again on the next update
                if (spectator.SendInput(in confirmed) is SendInputResult.FullQueue)
                    break;

                logger.Write(LogLevel.Trace, $"pushing frame {nextFrame} to {spectator.Player}");
                nextFrame++;
            }
        }
    }

    void ConsumeProtocolInputEvents()
    {
        while (peerInputEventQueue.TryConsume(out var gameInputEvent))
        {
            var (player, eventInput) = gameInputEvent;
            if (!player.IsRemote())
            {
                logger.Write(LogLevel.Warning, $"non-remote input received from {player}");
                continue;
            }

            if (localConnections[player].Disconnected)
                continue;

            var currentRemoteFrame = localConnections[player].LastFrame;
            var newRemoteFrame = eventInput.Frame;

            ThrowIf.Assert(currentRemoteFrame.IsNull || newRemoteFrame == currentRemoteFrame.Next());
            synchronizer.AddRemoteInput(player, eventInput);
            // Notify the other endpoints which frame we received from a peer
            logger.Write(LogLevel.Trace, $"setting remote connect status frame {player} to {eventInput.Frame}");
            localConnections[player].LastFrame = eventInput.Frame;
        }
    }

    void ConsumeProtocolNetworkEvents()
    {
        while (networkEventQueue.TryRead(out var evt))
            OnNetworkEvent(in evt);

        CheckInitialSync();
    }

    int FindFreeSpectatorSlot()
    {
        // a slot is free once its spectator was removed and the connection finished disconnecting:
        // its disconnect event was already raised, so disposing it does not raise another one
        for (var i = 0; i < spectators.Count; i++)
            if (spectators[i].Status is ProtocolStatus.Disconnected && !allPlayers.ContainsKey(spectators[i].Player.Id))
                return i;

        return spectators.Count;
    }

    // the same instance can be added again only after its old connection is gone:
    // its late disconnect event would be taken as coming from the new one
    bool IsDisconnectingSpectator(NetcodePlayer player)
    {
        for (var i = 0; i < spectators.Count; i++)
            if (ReferenceEquals(spectators[i].Player, player) &&
                spectators[i].Status is not ProtocolStatus.Disconnected)
                return true;

        return false;
    }

    // a removed spectator keeps its index, so after its slot is reused the index points to another spectator
    bool OwnsSpectatorSlot(NetcodePlayer player) =>
        player.Index >= 0
        && player.Index < spectators.Count
        && ReferenceEquals(spectators[player.Index].Player, player);

    void RemoveSpectator(NetcodePlayer player)
    {
        // a late event of a removed spectator (still queued when its slot was reused)
        // must not touch the spectator that now owns the slot
        if (!OwnsSpectatorSlot(player)) return;

        spectators[player.Index].Disconnect();
        addedSpectators.Remove(player);
        allPlayers.Remove(player.Id);
    }

    void OnNetworkEvent(in ProtocolEventInfo evt)
    {
        var player = evt.Player;
        logger.Write(LogLevel.Trace, $"Session event: {evt} from {player}");

        if (player.Type is PlayerType.Remote)
        {
            // the disconnection was already reported: ignore the events of closing its connection
            if (localConnections[player].Disconnected)
                return;

            // reported by DisconnectPlayerQueue, after the simulation is adjusted
            if (evt.Type is PeerEvent.Disconnected)
            {
                DisconnectPlayer(player);
                return;
            }
        }

        callbacks.OnPeerEvent(player, in evt.EventInfo);
        switch (evt.Type)
        {
            case PeerEvent.SynchronizationFailure:
                if (player.IsSpectator())
                    RemoveSpectator(player);

                break;

            case PeerEvent.Disconnected:
                switch (player.Type)
                {
                    case PlayerType.Spectator:
                        RemoveSpectator(player);
                        break;
                }

                break;

            case PeerEvent.ChecksumMismatch:
                if (player.Type is PlayerType.Spectator)
                    RemoveSpectator(player);
                else
                {
                    Close();
                    udp.Stop();
                }

                break;
        }
    }

    void DisconnectPlayerQueue(NetcodePlayer player, in Frame syncTo)
    {
        var frameCount = synchronizer.CurrentFrame;
        endpoints[player.Index]?.Disconnect();
        ref var connStatus = ref localConnections[player];
        logger.Write(LogLevel.Debug,
            $"Changing player {player} local connect status for last frame from {connStatus.LastFrame.Number} to {syncTo} on disconnect request (current: {frameCount})");
        connStatus.Disconnected = true;
        connStatus.LastFrame = syncTo;

        if (closed) return;

        if (syncTo < frameCount && !syncTo.IsNull)
        {
            logger.Write(LogLevel.Information,
                $"adjusting simulation to account for the fact that {player} disconnected on frame {syncTo}");
            synchronizer.AdjustSimulation(syncTo);
            logger.Write(LogLevel.Information, "finished adjusting simulation.");
        }

        callbacks.OnPeerEvent(player, new(PeerEvent.Disconnected));
        CheckInitialSync();
    }

    Frame MinimumFrame2Players()
    {
        // discard confirmed frames as appropriate
        Frame totalMinConfirmed = Frame.MaxValue;
        var eps = CollectionsMarshal.AsSpan(endpoints);
        for (var i = 0; i < eps.Length; i++)
        {
            var queueConnected = true;
            if (eps[i] is { IsRunning: true } endpoint)
                queueConnected = endpoint.GetPeerConnectStatus(i, out _);

            ref var localConn = ref localConnections[i];

            if (!localConn.Disconnected)
                totalMinConfirmed = Frame.Min(localConnections[i].LastFrame, totalMinConfirmed);

            logger.Write(LogLevel.Trace,
                $"Queue {i} => connected: {!localConn.Disconnected}; last received: {localConn.LastFrame}; min confirmed: {totalMinConfirmed}");

            if (!queueConnected && !localConn.Disconnected && eps[i] is { Player: var handler })
            {
                logger.Write(LogLevel.Information, $"disconnecting {i} by remote request");
                DisconnectPlayerQueue(handler, in totalMinConfirmed);
            }

            logger.Write(LogLevel.Trace, $"Queue {i} => min confirmed = {totalMinConfirmed}");
        }

        return totalMinConfirmed;
    }

    Frame MinimumFrameNPlayers()
    {
        // discard confirmed frames as appropriate
        var totalMinConfirmed = Frame.MaxValue;
        var eps = CollectionsMarshal.AsSpan(endpoints);
        for (var queue = 0; queue < NumberOfPlayers; queue++)
        {
            var queueConnected = true;
            var queueMinConfirmed = Frame.MaxValue;
            logger.Write(LogLevel.Trace, $"considering queue {queue}");
            for (var i = 0; i < eps.Length; i++)
            {
                // we're going to do a lot of logic here in consideration of endpoint i.
                // keep accumulating the minimum confirmed point for all n*n packets and
                // throw away the rest.
                if (eps[i] is { IsRunning: true } endpoint)
                {
                    var connected = endpoint.GetPeerConnectStatus(queue, out var lastReceived);
                    queueConnected = queueConnected && connected;
                    queueMinConfirmed = Frame.Min(lastReceived, queueMinConfirmed);
                    logger.Write(LogLevel.Trace,
                        $"Queue {i} => connected: {connected}; last received: {lastReceived}; min confirmed: {queueMinConfirmed}");
                }
                else
                    logger.Write(LogLevel.Trace, $"Queue {i}: ignoring... not running.");
            }

            ref var localStatus = ref localConnections[queue];
            // merge in our local status only if we're still connected!
            if (!localStatus.Disconnected)
                queueMinConfirmed = Frame.Min(localStatus.LastFrame, queueMinConfirmed);
            logger.Write(LogLevel.Trace,
                $"[Endpoint {queue}]: connected = {!localStatus.Disconnected}; last received = {localStatus.LastFrame}, queue min confirmed = {queueMinConfirmed}");
            if (queueConnected)
                totalMinConfirmed = Frame.Min(queueMinConfirmed, totalMinConfirmed);
            else
            {
                // check to see if this disconnect notification is further back than we've been before.  If
                // so, we need to re-adjust.  This can happen when we detect our own disconnect at frame n
                // and later receive a disconnect notification for frame n-1.
                if ((!localStatus.Disconnected || localStatus.LastFrame > queueMinConfirmed)
                    && eps[queue] is { Player: var handle })
                {
                    logger.Write(LogLevel.Information, $"disconnecting queue {queue} by remote request");
                    DisconnectPlayerQueue(handle, in queueMinConfirmed);
                }
            }

            logger.Write(LogLevel.Trace, $"[Endpoint {queue}] total min confirmed = {totalMinConfirmed}");
        }

        return totalMinConfirmed;
    }
}
