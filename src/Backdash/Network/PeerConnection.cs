using System.Diagnostics;
using System.Runtime.CompilerServices;

using Backdash.Core;
using Backdash.Data;
using Backdash.Network.Client;
using Backdash.Network.Messages;
using Backdash.Network.Protocol;
using Backdash.Network.Protocol.Comm;
using Backdash.Options;
using Backdash.Synchronizing;
using Backdash.Synchronizing.Input;
using Backdash.Synchronizing.State;

namespace Backdash.Network;

sealed class PeerConnection<TInput> : IDisposable where TInput : unmanaged
{
    readonly ProtocolOptions options;
    readonly ProtocolState state;
    readonly Logger logger;
    readonly TimeSync<TInput> timeSync;
    readonly IProtocolNetworkEventHandler networkEventHandler;
    readonly ProtocolSynchronizer syncRequest;
    readonly ProtocolInbox<TInput> inbox;
    readonly ProtocolOutbox outbox;
    readonly ProtocolInputBuffer<TInput> inputBuffer;
    readonly ChecksumStore checksumStore;
    readonly CancellationTokenRegistration tokenRegistration;
    readonly bool disconnectCheckEnabled;
    readonly bool networkStatsEnabled;
    readonly bool consistencyCheckEnabled;
    readonly long resendInputInterval;
    readonly long qualityReportInterval;
    readonly long networkStatsInterval;
    readonly long consistencyCheckInterval;
    long nextResendInput;
    long nextQualityReport;
    long nextNetworkStats;
    long nextConsistencyCheck;
    long startedAt;
    bool disposed;

    public PeerConnection(
        ProtocolOptions options,
        ProtocolState state,
        Logger logger,
        TimeSync<TInput> timeSync,
        IProtocolNetworkEventHandler networkEventHandler,
        ProtocolSynchronizer syncRequest,
        ProtocolInbox<TInput> inbox,
        ProtocolOutbox outbox,
        ProtocolInputBuffer<TInput> inputBuffer,
        ChecksumStore checksumStore
    )
    {
        this.options = options;
        this.state = state;
        this.logger = logger;
        this.timeSync = timeSync;
        this.networkEventHandler = networkEventHandler;
        this.syncRequest = syncRequest;
        this.inbox = inbox;
        this.outbox = outbox;
        this.inputBuffer = inputBuffer;
        this.checksumStore = checksumStore;
        disconnectCheckEnabled = options.IsDisconnectTimeoutEnabled();
        networkStatsEnabled = options.IsNetworkPackageStatsEnabled();
        consistencyCheckEnabled = options.IsConsistencyCheckEnabled();
        resendInputInterval = ToTimestamp(options.ResendInputInterval);
        qualityReportInterval = ToTimestamp(options.QualityReportInterval);
        networkStatsInterval = ToTimestamp(options.NetworkPackageStatsInterval);
        consistencyCheckInterval = ToTimestamp(options.ConsistencyCheckInterval);

        tokenRegistration = state.StoppingToken.Register(Disconnect);
    }

    static long ToTimestamp(TimeSpan interval) => interval.Ticks * Stopwatch.Frequency / TimeSpan.TicksPerSecond;

    public void Dispose()
    {
        state.CurrentStatus = ProtocolStatus.Disconnected;

        if (Interlocked.CompareExchange(ref disposed, true, false))
            return;

        if (!state.StoppingTokenSource.IsCancellationRequested)
            state.StoppingTokenSource.Cancel();

        DispatchDisconnectEvent();
        tokenRegistration.Dispose();
    }

    public void Disconnect()
    {
        if (!state.StoppingTokenSource.IsCancellationRequested)
        {
            state.CurrentStatus = ProtocolStatus.Disconnecting;
            logger.Write(LogLevel.Debug, $"Begin player disconnection: {state.Player}");
            DispatchInterruptedEvent(options.ShutdownTime);
            state.StoppingTokenSource.CancelAfter(options.ShutdownTime);
        }
        else
        {
            if (state.CurrentStatus is ProtocolStatus.Disconnected)
                return;

            logger.Write(LogLevel.Debug, $"Player disconnected: {state.Player}");
            state.CurrentStatus = ProtocolStatus.Disconnected;
            DispatchDisconnectEvent();
        }
    }

    public void Start()
    {
        var now = Stopwatch.GetTimestamp();
        if (startedAt is 0)
        {
            nextResendInput = now + resendInputInterval;
            nextQualityReport = now + qualityReportInterval;
            nextNetworkStats = now + networkStatsInterval;
            nextConsistencyCheck = now + consistencyCheckInterval;
        }

        startedAt = now;
    }

    /// <summary>
    ///     Runs the periodic protocol work. Must be called from the game thread (once per frame),
    ///     so that the input buffer and protocol state are never touched by timer threads.
    /// </summary>
    public void Update()
    {
        switch (state.CurrentStatus)
        {
            case ProtocolStatus.Syncing:
                syncRequest.Update();
                break;
            case ProtocolStatus.Running:
                CheckDisconnection();
                RunPeriodicTasks(Stopwatch.GetTimestamp());
                if (options.RemotePlayerStatsEnabled)
                    GetNetworkStats(ref state.Player.NetworkStats);
                break;
            case ProtocolStatus.Disconnected:
                break;
        }
    }

    void RunPeriodicTasks(long now)
    {
        if (startedAt is 0) return;

        SendKeepAlive();

        if (now >= nextResendInput)
        {
            nextResendInput = now + resendInputInterval;
            ResendInputs();
        }

        if (now >= nextQualityReport)
        {
            nextQualityReport = now + qualityReportInterval;
            SendQualityReport();
        }

        if (networkStatsEnabled && now >= nextNetworkStats)
        {
            nextNetworkStats = now + networkStatsInterval;
            UpdateNetworkStats();
        }

        if (consistencyCheckEnabled && now >= nextConsistencyCheck)
        {
            nextConsistencyCheck = now + consistencyCheckInterval;
            ConsistencyCheck();
        }
    }

    public SendInputResult SendInput(in GameInput<TInput> input) => inputBuffer.SendInput(in input);
    public ProtocolStatus Status => state.CurrentStatus;
    public bool IsRunning => state.CurrentStatus is ProtocolStatus.Running;
    public NetcodePlayer Player => state.Player;
    public PeerAddress Address => state.PeerAddress;

    public double Ping
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        get => state.Stats.RoundTripTime;
    }

    // require idle input should be a configuration parameter
    public int GetRecommendWaitFrames() => timeSync.RecommendFrameWaitDuration();

    public void SetLocalFrameNumber(Frame localFrame, int fps)
    {
        /*
         * Estimate which frame the other guy is one by looking at the
         * last frame they gave us plus some delta for the one-way packet
         * trip time.
         */
        var deltaFrame = FrameSpan.FromMilliseconds(Ping, fps);
        var remoteFrame = (FrameSpan)inbox.LastReceivedInput.Frame + deltaFrame;
        /*
         * Our frame advantage is how many frames *behind* the other guy
         * we are.  Counter-intuitive, I know.  It's an advantage because
         * it means they'll have to predict more often and our moves will
         * pop more frequently.
         */
        state.Fairness.LocalFrameAdvantage = remoteFrame - localFrame;
    }

    public bool SendInputAck()
    {
        if (inbox.LastReceivedInput.Frame.IsNull)
            return true;

        ProtocolMessage msg = new(MessageType.InputAck)
        {
            InputAck = new()
            {
                AckFrame = inbox.LastReceivedInput.Frame,
            },
        };
        return outbox.SendMessage(in msg);
    }

    public void GetNetworkStats(ref PeerNetworkStats info)
    {
        var stats = state.Stats;
        info.Valid = true;
        info.Ping = stats.RoundTripTime;
        info.PendingInputCount = inputBuffer.PendingNumber;
        info.LastAckedFrame = inbox.LastAckedFrame;
        info.RemoteFramesBehind = state.Fairness.RemoteFrameAdvantage;
        info.LocalFramesBehind = state.Fairness.LocalFrameAdvantage;
        info.Send.LastFrame = inputBuffer.LastSent.Frame;
        info.Received.LastFrame = inbox.LastReceivedInput.Frame;

        if (!options.NetworkPackageStatsEnabled) return;
        info.Send.Fill(stats.Send);
        info.Received.Fill(stats.Received);
    }

    public bool GetPeerConnectStatus(int id, out Frame frame)
    {
        var peer = state.PeerConnectStatuses[id];
        frame = peer.LastFrame;
        return !peer.Disconnected;
    }

    public IPeerObserver<ProtocolMessage> GetUdpObserver() => inbox;
    public void Synchronize() => syncRequest.Synchronize();

    void CheckDisconnection()
    {
        if (state.Stats.Received.LastTime <= 0 || !disconnectCheckEnabled) return;
        var lastReceivedTime = Stopwatch.GetElapsedTime(state.Stats.Received.LastTime);
        if (lastReceivedTime > options.DisconnectNotifyStart &&
            DispatchInterruptedEvent(options.DisconnectTimeout - options.DisconnectNotifyStart))
        {
            logger.Write(LogLevel.Warning,
                $"{state.Player} endpoint has stopped receiving packets for {(int)lastReceivedTime.TotalMilliseconds}ms. Sending notification");
            return;
        }

        if (lastReceivedTime > options.DisconnectTimeout)
        {
            if (!DispatchDisconnectEvent()) return;
            logger.Write(LogLevel.Warning,
                $"{state.Player} endpoint has stopped receiving packets for {(int)lastReceivedTime.TotalMilliseconds}ms. Disconnecting");
        }
    }


    bool DispatchInterruptedEvent(TimeSpan timeout)
    {
        if (state.Connection is not { DisconnectNotifySent: false, DisconnectEventSent: false })
            return false;

        networkEventHandler.OnNetworkEvent(state.Player, new(PeerEvent.ConnectionInterrupted)
        {
            ConnectionInterrupted = new()
            {
                DisconnectTimeout = timeout,
            },
        });

        state.Connection.DisconnectNotifySent = true;

        return true;
    }

    bool DispatchDisconnectEvent()
    {
        if (state.Connection.DisconnectEventSent)
            return false;

        state.Connection.DisconnectEventSent = true;
        networkEventHandler.OnNetworkEvent(PeerEvent.Disconnected, state.Player);

        return true;
    }

    void SendKeepAlive()
    {
        var lastSend = state.Stats.Send.LastTime;
        if (lastSend is 0 || Stopwatch.GetElapsedTime(lastSend) < options.KeepAliveInterval)
            return;

        logger.Write(LogLevel.Information, "Sending keep alive packet");
        outbox.SendMessage(new(MessageType.KeepAlive)
        {
            KeepAlive = new(),
        });
    }

    void ResendInputs()
    {
        var lastReceivedInputTime = state.Stats.LastReceivedInputTime;
        if (lastReceivedInputTime <= 0 ||
            Stopwatch.GetElapsedTime(lastReceivedInputTime) <= options.ResendInputInterval)
            return;

        logger.Write(LogLevel.Information,
            $"{state.Player} haven't exchanged packets in a while (last received:{inbox.LastReceivedInput.Frame.Number} last sent:{inputBuffer.LastSent.Frame.Number}). Resending");

        inputBuffer.SendPendingInputs();
    }

    void SendQualityReport()
    {
        outbox.SendMessage(new(MessageType.QualityReport)
        {
            QualityReport = new()
            {
                Ping = Stopwatch.GetTimestamp(),
                FrameAdvantage = state.Fairness.LocalFrameAdvantage.Frames,
            },
        });
    }

    void UpdateNetworkStats()
    {
        const int packageHeaderSize = UdpSocket.UdpHeaderSize + UdpSocket.IpAddressHeaderSize;
        var elapsed = Stopwatch.GetElapsedTime(startedAt);
        UpdateStats(ref state.Stats.Send);
        UpdateStats(ref state.Stats.Received);

        return;

        void UpdateStats(ref ProtocolState.PackagesStats stats)
        {
            var totalUdpHeaderSize = (ByteSize)(packageHeaderSize * stats.TotalPackets);
            stats.TotalBytesWithHeaders = stats.TotalBytes + totalUdpHeaderSize;
            stats.PackagesPerSecond = (float)(stats.TotalPackets * 1000f / elapsed.TotalMilliseconds);
            stats.Bandwidth = stats.TotalBytesWithHeaders / elapsed.TotalSeconds;
            stats.UdpOverhead =
                (float)(100.0 * (packageHeaderSize * stats.TotalPackets) / stats.TotalBytes.TotalBytes);
        }
    }

    void ConsistencyCheck()
    {
        var consistency = state.Consistency;
        var lastReceivedFrame = inbox.LastReceivedInput.Frame;
        var askedFrame = consistency.AskedFrame;

        // keep asking for the same frame until it is answered, so links with RTT > interval still converge.
        // pick a new one only when there is none pending or it may be gone from the remote checksum store.
        if (askedFrame.IsNull || lastReceivedFrame.Number - askedFrame.Number > options.ConsistencyCheckStoreSize / 2)
        {
            var checkFrame = lastReceivedFrame.Number - options.ConsistencyCheckDistance;
            if (checkFrame <= 1) return;
            askedFrame = new(checkFrame);
            if (checksumStore.Get(askedFrame).IsEmpty) return;
            consistency.AskedFrame = askedFrame;
        }

        if (consistency.LastCheck is 0)
            consistency.LastCheck = Stopwatch.GetTimestamp();

        var elapsed = Stopwatch.GetElapsedTime(consistency.LastCheck);
        if (elapsed > options.ConsistencyCheckTimeout && options.ConsistencyCheckTimeout > TimeSpan.Zero)
        {
            logger.Write(LogLevel.Error,
                $"Consistency check timeout ({elapsed.TotalSeconds:F2} seconds) on frame {lastReceivedFrame.Number}. Disconnecting");
            Disconnect();
            return;
        }

        logger.Write(LogLevel.Debug, $"Begin consistency-check request for frame {askedFrame.Number}");

        outbox
            .SendMessage(new(MessageType.ConsistencyCheckRequest)
            {
                ConsistencyCheckRequest = new()
                {
                    Frame = askedFrame,
                },
            });
    }
}
