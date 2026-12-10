using System.Collections.Frozen;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using Backdash.Core;
using Backdash.Network;
using Backdash.Network.Client;
using Backdash.Network.Messages;
using Backdash.Network.Protocol;
using Backdash.Options;
using Backdash.Serialization;
using Backdash.Synchronizing.Input;
using Backdash.Synchronizing.Input.Confirmed;
using Backdash.Synchronizing.Random;
using Backdash.Synchronizing.State;

namespace Backdash.Backends;

sealed class SpectatorSession<TInput> : INetcodeSession<TInput> where TInput : unmanaged
{
    readonly Logger logger;
    readonly PeerClient<ProtocolMessage> udp;
    readonly EndPoint hostEndpoint;
    readonly NetcodeOptions options;
    readonly NetcodeJobManager jobManager;
    readonly ConnectionsState localConnections = new(0);
    readonly GameInput<ConfirmedInputs<TInput>>[] inputs;
    readonly PeerConnection<ConfirmedInputs<TInput>> host;
    readonly FrozenSet<NetcodePlayer> fakePlayers;
    readonly FrozenDictionary<Guid, NetcodePlayer> playerMap;
    readonly IDeterministicRandom<TInput> random;
    readonly ProtocolNetworkEventQueue networkEventQueue;

    // inputs are published by the network receive thread and consumed on the game thread
    readonly ProtocolInputEventQueue<ConfirmedInputs<TInput>> hostInputQueue = new();
    readonly PluginManager plugins;

    INetcodeSessionHandler callbacks;
    bool isSynchronizing;
    Task backgroundJobTask = Task.CompletedTask;
    bool disposed;
    long lastReceivedInputTime;
    SynchronizedInput<TInput>[] syncInputBuffer = [];
    TInput[] inputBuffer = [];
    bool closed;
    readonly IStateStore stateStore;
    readonly IChecksumProvider checksumProvider;
    readonly EndiannessNumberSerializer numberSerializer;

    public Frame CurrentFrame { get; private set; } = Frame.Zero;
    public int NumberOfPlayers { get; private set; }
    public Endianness StateSerializationEndianness { get; }

    public SpectatorSession(
        SpectatorOptions spectatorOptions,
        NetcodeOptions options,
        SessionServices<TInput> services
    )
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(spectatorOptions);
        ArgumentNullException.ThrowIfNull(spectatorOptions.HostAddress);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.LocalPort);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.FrameRate);

        this.options = options;
        hostEndpoint = spectatorOptions.GetHostEndPoint();
        jobManager = services.JobManager;
        random = services.DeterministicRandom;
        logger = services.Logger;
        stateStore = services.StateStore;
        checksumProvider = services.ChecksumProvider;
        plugins = services.PluginManager;
        NumberOfPlayers = options.NumberOfPlayers;
        IBinarySerializer<ConfirmedInputs<TInput>> inputGroupSerializer =
            new ConfirmedInputsSerializer<TInput>(services.InputSerializer);
        PeerObserverGroup<ProtocolMessage> peerObservers = new();
        inputs = new GameInput<ConfirmedInputs<TInput>>[options.SpectatorInputBufferLength];
        callbacks = services.SessionHandler;
        StateSerializationEndianness = options.GetStateSerializationEndianness();
        numberSerializer = EndiannessSerializer.Get(StateSerializationEndianness);
        udp = services.PeerClientFactory.CreateClient(options.LocalPort, peerObservers);
        ConfigureJobs(services);

        var magicNumber = services.Random.SyncNumber();

        networkEventQueue = new();
        PeerConnectionFactory peerConnectionFactory = new(
            networkEventQueue, services.Random, logger, udp,
            options.Protocol, options.TimeSync, services.ChecksumStore
        );

        ProtocolState protocolState =
            new(new(0, PlayerType.Remote, hostEndpoint), hostEndpoint, localConnections, magicNumber);

        var inputGroupComparer = ConfirmedInputComparer<TInput>.Create(services.InputComparer);
        host = peerConnectionFactory.Create(protocolState, inputGroupSerializer, hostInputQueue, inputGroupComparer);

        fakePlayers = Enumerable.Range(0, options.NumberOfPlayers)
            .Select(x => new NetcodePlayer((sbyte)x, PlayerType.Remote)).ToFrozenSet();
        playerMap = fakePlayers.ToFrozenDictionary(x => x.Id, x => x);

        stateStore.Initialize(options.TotalSavedFramesAllowed);
        peerObservers.Add(host.GetUdpObserver());
        isSynchronizing = true;
        plugins.OnEndpointAdded(this, host.Address, host.Player);
        host.Synchronize();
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
        if (Interlocked.CompareExchange(ref disposed, true, false)) return;
        Close();
        udp.Dispose();
        DisposeInternal();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.CompareExchange(ref disposed, true, false)) return;
        Close();
        await udp.DisposeAsync();
        DisposeInternal();
        await WaitUntilFinish();
    }

    void DisposeInternal()
    {
        plugins.Dispose();
        logger.Dispose();
        networkEventQueue.Dispose();
        hostInputQueue.Dispose();
        jobManager.Dispose();
    }

    public void Close()
    {
        if (closed) return;
        closed = true;
        logger.Write(LogLevel.Information, "Shutting down connections");
        plugins.OnClose(this);
        plugins.OnEndpointClosed(this, host.Address, host.Player);
        host.Dispose();
        callbacks.OnSessionClose();
    }

    public int TargetFrameRate => options.FrameRate;
    public FrameSpan RollbackFrames => FrameSpan.Zero;
    public FrameSpan DynamicFrameDelay => FrameSpan.Zero;
    public FrameSpan FramesBehind => FrameSpan.Zero;
    public bool IsInRollback => false;
    public SavedState GetSavedState() => stateStore.Last();
    public SavedState? GetSavedState(Frame frame) => stateStore.Get(frame);
    public INetcodeRandom Random => random;
    public INetcodeSessionHandler GetHandler() => callbacks;
    public int NumberOfSpectators => 0;
    public int LocalPort => udp.BindPort;
    public double MaxPing => host.Ping;
    public Endianness InputSerializationEndianness => options.Protocol.NetworkSerializationEndianness;
    public ReadOnlySpan<SynchronizedInput<TInput>> CurrentSynchronizedInputs => syncInputBuffer;

    public ReadOnlySpan<TInput> CurrentInputs => inputBuffer;

    public SessionMode Mode => SessionMode.Spectator;

    public void DisconnectPlayer(NetcodePlayer player) { }
    public ResultCode AddLocalInput(NetcodePlayer player, in TInput localInput) => ResultCode.Ok;
    public IReadOnlySet<NetcodePlayer> GetPlayers() => fakePlayers;
    public IReadOnlySet<NetcodePlayer> GetSpectators() => FrozenSet<NetcodePlayer>.Empty;
    public NetcodePlayer? GetPlayer(Guid id) => playerMap.GetValueOrDefault(id);

    public void WriteLog(LogLevel level, string message) => logger.Write(level, message);
    public void WriteLog(string message, Exception? error = null) => logger.Write(message, error);

    public ResultCode AddPlayer(NetcodePlayer player) => ResultCode.NotSupported;

    public void Pump()
    {
        plugins.OnPump(this);
        udp.Socket.Update();
    }

    public void BeginFrame()
    {
        plugins.OnFrameBegin(this, isSynchronizing);
        udp.Socket.Update();
        ConsumeProtocolNetworkEvents();
        host.Update();
        jobManager.ThrowIfError();
        if (isSynchronizing || closed) return;
        ConsumeHostInputs();

        if (lastReceivedInputTime > 0 &&
            Stopwatch.GetElapsedTime(lastReceivedInputTime) > options.Protocol.DisconnectTimeout)
            Close();

        if (CurrentFrame.Number == 0)
            SaveCurrentFrame();
    }

    public void AdvanceFrame()
    {
        logger.Write(LogLevel.Debug, $"[End Frame {CurrentFrame}]");
        CurrentFrame++;
        SaveCurrentFrame();
        plugins.OnFrameEnd(this);
    }

    public PlayerConnectionStatus GetPlayerStatus(NetcodePlayer player) => host.Status.ToPlayerStatus();

    public bool UpdateNetworkStats(NetcodePlayer player)
    {
        var info = player.NetworkStats;

        if (isSynchronizing)
        {
            info.Valid = false;
            return false;
        }

        host.GetNetworkStats(ref info);
        return true;
    }

    public void SetFrameDelay(NetcodePlayer player, int delayInFrames) { }
    public void SetFrameDelay(int delayInFrames) { }

    public void Start(CancellationToken stoppingToken = default)
    {
        plugins.OnStart(this);
        backgroundJobTask = jobManager.Start(options.UseBackgroundThreads, stoppingToken);
        logger.Write(LogLevel.Information, $"Spectating started on host {hostEndpoint}");
    }

    public async ValueTask WaitUntilFinish(CancellationToken stoppingToken = default)
    {
        jobManager.Stop(TimeSpan.Zero);
        await backgroundJobTask.WaitAsync(stoppingToken).ConfigureAwait(false);
    }

    [MemberNotNull(nameof(callbacks))]
    public void SetHandler(INetcodeSessionHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        callbacks = handler;
    }

    void ConsumeProtocolNetworkEvents()
    {
        while (networkEventQueue.TryRead(out var evt))
            OnNetworkEvent(in evt);
    }

    void OnNetworkEvent(in ProtocolEventInfo evt)
    {
        callbacks.OnPeerEvent(evt.Player, in evt.EventInfo);

        switch (evt.Type)
        {
            case PeerEvent.Synchronized:
                callbacks.OnSessionStart();
                isSynchronizing = false;
                host.Start();
                break;
            case PeerEvent.SynchronizationFailure or PeerEvent.ChecksumMismatch:
                Close();
                break;
        }
    }

    public ResultCode SynchronizeInputs()
    {
        if (isSynchronizing)
            return ResultCode.NotSynchronized;

        ref var input = ref inputs[CurrentFrame.Number % inputs.Length];
        if (input.Data.Count is 0 && CurrentFrame == Frame.Zero)
            return ResultCode.NotSynchronized;

        if (input.Frame.Number < CurrentFrame.Number)
        {
            // Haven't received the input from the host yet.
            return ResultCode.NotReady;
        }

        if (input.Frame.Number > CurrentFrame.Number)
        {
            // The host is way far ahead of the spectator.
            // This should not happen. The input will be dropped.
            return ResultCode.InputDropped;
        }

        ThrowIf.Assert(input.Data.Count > 0);
        NumberOfPlayers = input.Data.Count;

        if (syncInputBuffer.Length != NumberOfPlayers)
        {
            Array.Resize(ref syncInputBuffer, NumberOfPlayers);
            Array.Resize(ref inputBuffer, syncInputBuffer.Length);
        }

        for (var i = 0; i < NumberOfPlayers; i++)
        {
            syncInputBuffer[i] = new(input.Data.Inputs[i], false);
            inputBuffer[i] = input.Data.Inputs[i];
        }

        random.UpdateSeed(CurrentFrame, inputBuffer, extraSeedState);
        return ResultCode.Ok;
    }

    uint extraSeedState;
    public void SetRandomSeed(uint seed, uint extraState = 0) => extraSeedState = unchecked(seed + extraState);

    void SaveCurrentFrame()
    {
        ref var nextState = ref stateStore.Next();

        BinaryBufferWriter writer = new(nextState.GameState, numberSerializer);
        callbacks.SaveState(CurrentFrame, ref writer);
        nextState.Frame = CurrentFrame;
        nextState.Checksum = checksumProvider.Compute(nextState.GameState.WrittenSpan);

        stateStore.Advance();
        logger.Write(LogLevel.Trace, $"spectator: saved frame {nextState.Frame} (checksum: {nextState.Checksum}).");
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
            return false;

        ThrowIf.Assert(savedFrame.Frame == frame);

        logger.Write(LogLevel.Trace,
            $"Loading replay frame {savedFrame.Frame} (checksum: {savedFrame.Checksum})");

        var offset = 0;
        BinaryBufferReader reader = new(savedFrame.GameState.WrittenSpan, ref offset, numberSerializer);
        callbacks.LoadState(frame, ref reader);
        CurrentFrame = savedFrame.Frame;
        return true;
    }

    public void LoadSnapshot(StateSnapshot snapshot) =>
        throw new InvalidOperationException("Loading snapshot is not support by this session type");

    void ConsumeHostInputs()
    {
        var lastFrame = Frame.Null;
        while (hostInputQueue.TryPeek(out var evt))
        {
            lastReceivedInputTime = Stopwatch.GetTimestamp();

            // keep it queued while its slot still holds an input not consumed yet
            if (evt.Input.Frame.Number >= CurrentFrame.Number + inputs.Length)
                break;

            hostInputQueue.TryConsume(out _);
            inputs[evt.Input.Frame.Number % inputs.Length] = evt.Input;
            lastFrame = evt.Input.Frame;
        }

        if (lastFrame.IsNull) return;
        host.SetLocalFrameNumber(lastFrame, TargetFrameRate);
        host.SendInputAck();
    }

    bool INetcodeSession.TryGetRemotePlayer([NotNullWhen(true)] out NetcodePlayer? player)
    {
        player = host.Player;
        return true;
    }
}
