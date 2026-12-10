using Backdash.Core;
using Backdash.Network;
using Backdash.Network.Client;
using Backdash.Synchronizing.Input.Confirmed;
using Backdash.Synchronizing.State;

namespace Backdash.Options;

/// <summary>
///     Configurations for sessions.
/// </summary>
/// <seealso cref="RollbackNetcode" />
/// <seealso cref="INetcodeSession{TInput}" />
public sealed record NetcodeOptions
{
    /// <summary>
    ///     Local Port for UDP connections.
    /// </summary>
    /// <seealso cref="UdpSocket" />
    /// <value>Defaults to <c>random port</c></value>
    public int LocalPort { get; set; }

    /// <summary>
    ///     Session number of players. <br/>
    ///     Can't be greater than <see cref="Max.NumberOfPlayers" />.
    /// </summary>
    /// <value>Defaults to <c>2</c></value>
    public int NumberOfPlayers { get; set; } = 2;

    /// <summary>
    ///     Minimum interval, in frames, between time synchronization notifications
    ///     (<see cref="INetcodeSessionHandler.TimeSync"/>).
    /// </summary>
    /// <seealso cref="TimeSync" />
    /// <seealso cref="TimeSyncOptions" />
    /// <value>Defaults to <c>240</c> frames</value>
    public int SynchronizationInterval { get; set; } = 240;

    /// <summary>
    ///     Sets the <see cref="Endianness" /> used for state serialization.<br/>
    ///     If <see langword="null"/>, the <see cref="ProtocolOptions.NetworkSerializationEndianness" /> will be used.
    /// </summary>
    /// <seealso cref="Platform.Endianness" />
    /// <value>Defaults to <see cref="Endianness.LittleEndian" /></value>
    public Endianness? StateSerializationEndianness { get; set; } = Endianness.LittleEndian;

    internal Endianness GetStateSerializationEndianness() =>
        StateSerializationEndianness ?? Protocol.NetworkSerializationEndianness;

    /// <summary>
    ///     Max length for player input queues.
    /// </summary>
    /// <value>Defaults to <c>128</c></value>
    public int InputQueueLength { get; set; } = 128;

    /// <summary>
    ///     Max length for spectator input queues.
    /// </summary>
    /// <value>Defaults to <see cref="InputQueueLength" /></value>
    public int SpectatorInputBufferLength { get; set; }

    /// <summary>
    ///     Max allowed prediction frames.
    /// </summary>
    /// <seealso cref="ResultCode.PredictionThreshold" />
    /// <value>Defaults to <c>16</c></value>
    public int PredictionFrames { get; set; } = 16;

    /// <summary>
    ///     Value to be incremented on <see cref="PredictionFrames" /> in state store.
    /// </summary>
    /// <value>Defaults to <c>2</c></value>
    /// <seealso cref="IStateStore.Initialize" />
    /// <seealso cref="IStateStore" />
    public int PredictionFramesOffset { get; set; } = 2;

    /// <summary>
    ///     Number of frames to delay local input.
    /// </summary>
    /// <value>Defaults to <c>2</c></value>
    public int InputDelayFrames { get; set; } = 2;

    /// <summary>
    ///     Value to override the total number of <see cref="SavedState" /> in state store.
    /// </summary>
    /// <value>Defaults to <see cref="PredictionFrames" /> + <see cref="PredictionFramesOffset"/></value>
    /// <seealso cref="IStateStore" />
    public int SaveStateCount { get; set; }

    internal int TotalSavedFramesAllowed => Math.Max(PredictionFrames + PredictionFramesOffset, SaveStateCount);

    /// <summary>
    ///     Size hint in bytes for state serialization pre-allocation.
    /// </summary>
    /// <value>Defaults to <c>512</c> bytes</value>
    public int StateSizeHint { get; set; } = 512;

    /// <summary>
    ///     Config <see cref="UdpSocket" /> to use IPv6.
    /// </summary>
    /// <value>Defaults to <see langword="false" /></value>
    public bool UseIPv6 { get; set; }

    /// <summary>
    ///     Target frame rate for the session. <br />
    ///     Used to estimate fairness (frame advantage) over peers.
    /// </summary>
    /// <value>Defaults to <see cref="FrameTime.DefaultFrameRate" /></value>
    /// <seealso cref="FrameTime"/>
    public int FrameRate { get; set; } = FrameTime.DefaultFrameRate;

    /// <summary>
    ///     Initial seed for <see cref="ServicesConfig{TInput}.DeterministicRandom"/>
    /// </summary>
    /// <value>Defaults to <c>0</c></value>
    public uint DeterministicRandomInitialSeed { get; set; }

    /// <summary>
    ///     If true, <see cref="SessionMode.Remote"/> and <see cref="SessionMode.Local"/> sessions
    ///     will keep all the confirmed inputs in-memory
    /// </summary>
    /// <value>Defaults to <see langword="false" /></value>
    /// <seealso cref="INetcodeSession{TInput}.GetSavedInputs"/>
    /// <seealso cref="ConfirmedInputHistoryCapacity"/>
    public bool SaveConfirmedInputHistory { get; set; }

    /// <summary>
    ///     Initial capacity (in frames) of the in-memory confirmed input history.
    /// </summary>
    /// <value>Defaults to <see cref="MemoryInputListener{TInput}.DefaultInitialCapacity"/></value>
    /// <seealso cref="SaveConfirmedInputHistory"/>
    public int ConfirmedInputHistoryCapacity { get; set; } = MemoryInputListener<byte>.DefaultInitialCapacity;

    /// <summary>
    ///     Enable or disable the ping-based input frame delay.
    /// </summary>
    /// <value>Defaults to <see langword="true" /></value>
    /// <seealso cref="DynamicFrameDelayPing"/>
    /// <seealso cref="MaxDynamicFrameDelay"/>
    public bool DynamicFrameDelayEnabled { get; set; } = true;

    /// <summary>
    ///     Defines the amount of ping that should be converted to a single input delay frame (in milliseconds).<br/>
    /// </summary>
    /// <value>Defaults to <c>100</c></value>
    public float DynamicFrameDelayPing { get; set; } = 100;

    /// <summary>
    ///     Max allowed dynamic input delay frames.
    /// </summary>
    /// <seealso cref="DynamicFrameDelayPing"/>
    /// <value>Defaults to <c>5</c></value>
    public int MaxDynamicFrameDelay { get; set; } = 5;

    /// <summary>Time synchronization options.</summary>
    /// <seealso cref="TimeSyncOptions" />
    public TimeSyncOptions TimeSync { get; set; } = new();

    /// <summary>Logging options.</summary>
    /// <seealso cref="LoggerOptions" />
    public LoggerOptions Logger { get; set; } = new();

    /// <summary>Networking Protocol options.</summary>
    /// <seealso cref="ProtocolOptions" />
    public ProtocolOptions Protocol { get; set; } = new();

    /// <summary>
    ///     When true, the session background jobs (e.g. network receive/send loops) are started on the thread pool.
    ///     When false, they start synchronously on the thread that calls <see cref="INetcodeSession.Start" />.
    /// </summary>
    /// <value>Defaults to <c>true</c></value>
    public bool UseBackgroundThreads { get; set; } = true;

    /// <summary>Smooth factor for the session rollback frames counter, clamped to the inclusive range from 0 to 1.</summary>
    /// <seealso cref="INetcodeSessionInfo.RollbackFrames"/>
    /// <value>Defaults to <c>0.2f</c></value>
    public float RollbackFramesSmoothFactor { get; set; } = 0.2f;

    /// <summary>
    ///     Custom metadata. <br/>
    ///     Useful for <see cref="INetcodePlugin"/> implementations.
    /// </summary>
    public Dictionary<string, object> Meta { get; init; } = [];

    internal void EnsureDefaults()
    {
        ArgumentNullException.ThrowIfNull(Protocol);
        ArgumentNullException.ThrowIfNull(TimeSync);
        ArgumentNullException.ThrowIfNull(Logger);
        ThrowIf.NotDefined(Logger.EnabledLevel);
        ThrowIf.NotDefined(StateSerializationEndianness);
        ThrowIf.NotInRange(NumberOfPlayers, 1, Max.NumberOfPlayers);
        ThrowIf.Negative(LocalPort);
        ThrowIf.NotPositive(SynchronizationInterval);
        ThrowIf.NotPositive(InputQueueLength);
        ThrowIf.NotPositive(PredictionFrames);
        ThrowIf.Negative(PredictionFramesOffset);
        ThrowIf.Negative(InputDelayFrames);
        ThrowIf.Negative(SaveStateCount);
        ThrowIf.NotPositive(StateSizeHint);
        ThrowIf.Negative(ConfirmedInputHistoryCapacity);
        ThrowIf.NotPositive(FrameRate);
        ThrowIf.Negative(MaxDynamicFrameDelay);
        ThrowIf.Negative(DynamicFrameDelayPing);
        ThrowIf.NotFinite(DynamicFrameDelayPing);
        ThrowIf.NotFinite(RollbackFramesSmoothFactor);

        // the input queue must hold every frame between the last confirmed and the current one plus the delay
        // PredictionFrames + InputDelayFrames + MaxDynamicFrameDelay + 1
        ArgumentOutOfRangeException.ThrowIfLessThan(InputQueueLength,
            PredictionFrames + InputDelayFrames + MaxDynamicFrameDelay + 1);

        if (MaxDynamicFrameDelay is 0 || DynamicFrameDelayPing is 0)
            DynamicFrameDelayEnabled = false;

        RollbackFramesSmoothFactor = Math.Clamp(RollbackFramesSmoothFactor, 0f, 1f);

        if ((long)PredictionFrames + PredictionFramesOffset > int.MaxValue)
            throw new InvalidOperationException("The total number of saved frames cannot exceed Int32.MaxValue.");

        ThrowIf.Negative(Protocol.UdpPacketBufferSize);
        if (Protocol.UdpPacketBufferSize is 0)
            Protocol.UdpPacketBufferSize = Max.NumberOfPlayers * Max.CompressedBytes * 2;

        ThrowIf.Negative(SpectatorInputBufferLength);
        if (SpectatorInputBufferLength is 0)
            SpectatorInputBufferLength = InputQueueLength;

        ThrowIf.NotPositive(SpectatorInputBufferLength);
        if (LocalPort is 0)
            LocalPort = NetUtils.FindFreePort(UseIPv6);

        ThrowIf.NotInRange(LocalPort, 1, ushort.MaxValue);

        TimeSync.Validate();
        Protocol.Validate();
    }

    internal NetcodeOptions CloneOptions()
    {
        ArgumentNullException.ThrowIfNull(Protocol);
        ArgumentNullException.ThrowIfNull(TimeSync);
        ArgumentNullException.ThrowIfNull(Logger);
        ArgumentNullException.ThrowIfNull(Meta);

        return this with
        {
            TimeSync = TimeSync with { },
            Protocol = Protocol with { },
            Logger = Logger with { },
            Meta = new(Meta),
        };
    }
}
