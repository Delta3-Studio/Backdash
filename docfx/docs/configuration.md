# Session Configuration

Every session is created by [`NetcodeSessionBuilder<TInput>`](xref:Backdash.NetcodeSessionBuilder%601), obtained
from [`RollbackNetcode.WithInputType`](xref:Backdash.RollbackNetcode). The builder holds a
[`NetcodeOptions`](xref:Backdash.Options.NetcodeOptions) instance (with nested
[`ProtocolOptions`](xref:Backdash.Options.ProtocolOptions),
[`TimeSyncOptions`](xref:Backdash.Options.TimeSyncOptions) and
[`LoggerOptions`](xref:Backdash.Options.LoggerOptions)), a
[`ServicesConfig<TInput>`](xref:Backdash.Options.ServicesConfig%601) with optional custom services, and the options of
the selected [session mode](session_modes.md).

This page lists every public option, its default value and the builder method that sets it.

## Ways to configure

There are three equivalent ways to set the options. They can be combined: each call changes the options held by the
builder, and the last write wins.

**1. Pass an options instance** with
[`WithOptions`](xref:Backdash.NetcodeSessionBuilder%601.WithOptions*). This replaces the whole
`NetcodeOptions` held by the builder, so call it before any other configuration method.

```csharp
using Backdash;
using Backdash.Options;

NetcodeOptions options = new()
{
    LocalPort = 9001,
    InputDelayFrames = 2,
    Logger = new(LogLevel.Information),
};

var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithOptions(options)
    .Build();
```

**2. Use a delegate** with [`Configure`](xref:Backdash.NetcodeSessionBuilder%601.Configure*), or with the
section-specific [`ConfigureProtocol`](xref:Backdash.NetcodeSessionBuilder%601.ConfigureProtocol*),
[`ConfigureTimeSync`](xref:Backdash.NetcodeSessionBuilder%601.ConfigureTimeSync*) and
[`ConfigureLogger`](xref:Backdash.NetcodeSessionBuilder%601.ConfigureLogger*):

```csharp
using System;
using Backdash;

var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .Configure(options =>
    {
        options.LocalPort = 9001;
        options.PredictionFrames = 12;
        options.Protocol.DisconnectTimeout = TimeSpan.FromSeconds(3);
    })
    .ConfigureTimeSync(timeSync => timeSync.RequireIdleInput = true)
    .Build();
```

**3. Use the fluent API**, a set of `With*` methods covering the most common options:

```csharp
using Backdash;

var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPort(9001)
    .WithInputDelayFrames(2)
    .WithPredictionFrames(12)
    .WithLogLevel(LogLevel.Information)
    .ForRemote()
    .Build();
```

> [!NOTE]
> [`Build`](xref:Backdash.NetcodeSessionBuilder%601.Build*) works on a copy of the options, so the same builder can be
> used to build more than one session. Options are validated in `Build`: an invalid value throws an
> `ArgumentException` (usually `ArgumentOutOfRangeException`) or an `InvalidOperationException` at that point. A few
> builder methods (such as `WithPlayerCount`, `WithInputDelayFrames` and `WithFrameRate`) also reject invalid arguments
> immediately.

## Netcode options

[`NetcodeOptions`](xref:Backdash.Options.NetcodeOptions) holds the general session settings. Options with no builder
method can be set with `Configure` or `WithOptions`.

| Option | Default | Builder method | Description |
|---|---|---|---|
| `LocalPort` | `0` (a free port is picked on `Build`) | `WithPort` | Local UDP port. When `0`, a free port is chosen. Must be between `1` and `65535` after that. |
| `NumberOfPlayers` | `2` | `WithPlayerCount` | Number of players (spectators excluded). Must be between `1` and `4`. Raised automatically on `Build` if more players were added with `WithPlayers`. Local and sync-test sessions without explicit players create this many local players. |
| `InputDelayFrames` | `2` | `WithInputDelayFrames` | Number of frames to delay local input. |
| `PredictionFrames` | `16` | `WithPredictionFrames` | Max allowed prediction frames. When reached, adding local input fails with [`ResultCode.PredictionThreshold`](xref:Backdash.ResultCode). |
| `PredictionFramesOffset` | `2` | `WithPredictionFramesOffset` | Extra saved states kept in the state store, on top of `PredictionFrames`. |
| `SaveStateCount` | `0` (uses `PredictionFrames + PredictionFramesOffset`) | `WithSaveStateCount` | Overrides the number of saved states in the state store. The effective value is the greater of this and `PredictionFrames + PredictionFramesOffset`. |
| `InputQueueLength` | `128` | `WithInputQueueLength` | Max length of the player input queues. See [validation](#validation-rules). |
| `SpectatorInputBufferLength` | `0` (uses `InputQueueLength`) | — | Max length of the spectator input buffer. |
| `StateSizeHint` | `512` bytes | `WithStateSizeHint` | Size hint for pre-allocating state serialization buffers. The builder method clamps the value to at least `8`. |
| `StateSerializationEndianness` | `Endianness.LittleEndian` | `WithStateSerializationEndianness` | [`Endianness`](xref:Backdash.Network.Endianness) used for state serialization. When `null`, `Protocol.NetworkSerializationEndianness` is used. |
| `FrameRate` | `60` | `WithFrameRate` | Target frame rate of the session, used to estimate frame advantage between peers. |
| `SynchronizationInterval` | `240` | `WithSynchronizationInterval` | Minimum number of frames between [`TimeSync`](xref:Backdash.INetcodeSessionHandler.TimeSync*) notifications. The builder method takes frames (`int` or `FrameSpan`) or a `TimeSpan`, converted with the `FrameRate` set at the time of the call. |
| `DynamicFrameDelayEnabled` | `true` | — | Enables ping-based input delay for local players in remote sessions, added on top of `InputDelayFrames`. Forced to `false` on `Build` when `MaxDynamicFrameDelay` or `DynamicFrameDelayPing` is `0`. |
| `DynamicFrameDelayPing` | `100` ms | `WithDynamicFrameDelayPing` | Amount of ping converted into one frame of dynamic input delay (the highest peer ping divided by this value, capped at `MaxDynamicFrameDelay`). |
| `MaxDynamicFrameDelay` | `5` | `WithMaxDynamicFrameDelay` | Max dynamic input delay frames. |
| `RollbackFramesSmoothFactor` | `0.2` | `WithRollbackCounterSmooth` | Smoothing factor of the [`RollbackFrames`](xref:Backdash.INetcodeSessionInfo.RollbackFrames) counter. Clamped to `[0, 1]` on `Build`. |
| `DeterministicRandomInitialSeed` | `0` | `WithInitialRandomSeed` | Initial seed of the deterministic random service. Only applied when the service's own initial seed is `0`. |
| `SaveConfirmedInputHistory` | `false` | `WithConfirmedInputHistory` | Keeps all confirmed inputs in memory (remote and local sessions). See [Confirmed Inputs](confirmed_inputs.md). |
| `ConfirmedInputHistoryCapacity` | `3600` (one minute at 60 fps) | `WithConfirmedInputHistory(int)` | Initial capacity, in frames, of the confirmed input history. The `int` overload also enables the history. |
| `UseIPv6` | `false` | `WithIPv6` | Configures the UDP socket to use IPv6. |
| `UseBackgroundThreads` | `true` | `WithBackgroundThreads` | Starts the session background tasks (such as the UDP socket loop) on the thread pool. |
| `Meta` | empty dictionary | — | Custom metadata, useful for [plugins](plugins.md). |
| `Protocol` | `new()` | `ConfigureProtocol` | [Protocol options](#protocol-options). |
| `TimeSync` | `new()` | `ConfigureTimeSync` | [Time synchronization options](#time-synchronization-options). |
| `Logger` | `new()` | `ConfigureLogger`, `WithLogLevel` | [Logger options](#logger-options). |

### Validation rules

The following constraints are checked by `Build`:

- `InputQueueLength` must be at least `PredictionFrames + InputDelayFrames + MaxDynamicFrameDelay + 1`, because the
  queue must hold every frame between the last confirmed frame and the current one, plus the input delay. With the
  defaults that is `16 + 2 + 5 + 1 = 24`. If you raise `PredictionFrames` or the delays, raise `InputQueueLength` too.
- `PredictionFrames`, `InputQueueLength`, `StateSizeHint`, `FrameRate` and `SynchronizationInterval` must be positive.
- `InputDelayFrames`, `PredictionFramesOffset`, `SaveStateCount`, `MaxDynamicFrameDelay`, `DynamicFrameDelayPing`,
  `ConfirmedInputHistoryCapacity` and `SpectatorInputBufferLength` must not be negative.
- `DynamicFrameDelayPing` and `RollbackFramesSmoothFactor` must be finite numbers.
- `Protocol`, `TimeSync` and `Logger` must not be `null`, and enum values must be defined.

## Protocol options

[`ProtocolOptions`](xref:Backdash.Options.ProtocolOptions) (`NetcodeOptions.Protocol`) controls the network protocol.
Use [`ConfigureProtocol`](xref:Backdash.NetcodeSessionBuilder%601.ConfigureProtocol*) to set any of them.

| Option | Default | Builder method | Description |
|---|---|---|---|
| `NetworkSerializationEndianness` | `Endianness.BigEndian` | `WithNetworkEndianness` | [`Endianness`](xref:Backdash.Network.Endianness) used for network messages. All peers must use the same value. |
| `UdpPacketBufferSize` | `0` (computed as `4 * 512 * 2` = `4096` bytes) | — | Size of the UDP socket message buffer, in bytes. When `0`, it is computed from the max number of players and the max compressed input size. |
| `MaxPendingInputs` | `64` | — | Max pending inputs in the sending queue. When reached, `AddLocalInput` returns [`ResultCode.InputDropped`](xref:Backdash.ResultCode). |
| `MaxPackageQueue` | `64` | — | Max pending outgoing UDP messages. When reached, the oldest message is dropped. |
| `NumberOfSyncRoundTrips` | `10` | `WithSyncRoundTrips` | Synchronization round trips needed to consider two peers synchronized. |
| `MaxSyncRetries` | `64` | — | Total synchronization request retries. When reached, the session raises [`PeerEvent.SynchronizationFailure`](xref:Backdash.PeerEvent). |
| `SyncFirstRetryInterval` | `500` ms | — | Wait time before the first synchronization retry. |
| `SyncRetryInterval` | `1000` ms | — | Wait time between the following synchronization retries. |
| `MaxSequenceDistance` | `32768` | — | Distance used to detect out-of-order packets. Must be between `1` and `32768`. |
| `KeepAliveInterval` | `200` ms | — | Sends a keep-alive packet when nothing was sent for this long. |
| `ResendInputInterval` | `200` ms | — | Resends pending inputs when no input was sent for this long. |
| `QualityReportInterval` | `1000` ms | `WithQualityReportInterval` | Interval between quality report packets (used to measure ping). |
| `DisconnectTimeoutEnabled` | `true` | `WithDisconnectTimeout(bool)` | Enables the disconnect timeout. |
| `DisconnectTimeout` | `5000` ms | `WithDisconnectTimeout(TimeSpan, bool?)` | A peer that sends no packet for this long is disconnected ([`PeerEvent.Disconnected`](xref:Backdash.PeerEvent)). `TimeSpan.Zero` disables the check. |
| `DisconnectNotifyStart` | `750` ms | `WithDisconnectNotifyStart` | Silence time before [`PeerEvent.ConnectionInterrupted`](xref:Backdash.PeerEvent) is raised. |
| `ShutdownTime` | `100` ms | — | Time to wait before ending the session. |
| `ConsistencyCheckEnabled` | `true` | `WithConsistencyCheck` | Enables periodic state checksum comparison between peers. |
| `ConsistencyCheckInterval` | `1` s | `WithConsistencyCheckInterval` | Interval between consistency checks. `TimeSpan.Zero` disables them. |
| `ConsistencyCheckDistance` | `8` | — | The checked frame is `LastAckedFrame - ConsistencyCheckDistance`. |
| `ConsistencyCheckStoreSize` | `250` | — | Number of frame checksums kept for consistency checks. |
| `ConsistencyCheckTimeout` | `10` s | — | Max time without a successful consistency check before the peer is disconnected. `TimeSpan.Zero` disables it. |
| `NetworkPackageStatsEnabled` | `false` | `WithNetworkPackageStats`, `WithPackageStats` | Collects package traffic statistics ([`PeerNetworkStats.Send`/`Received`](xref:Backdash.PeerNetworkStats)). |
| `NetworkPackageStatsInterval` | `1000` ms | — | Interval to recalculate package statistics. `TimeSpan.Zero` disables them. |
| `RemotePlayerStatsEnabled` | `false` | `WithPlayerStats` | Updates [`NetcodePlayer.NetworkStats`](xref:Backdash.NetcodePlayer.NetworkStats) of remote players on every frame. |
| `NetworkLatency` | `TimeSpan.Zero` | `WithNetworkLatency` | Simulated random latency added to outgoing packets, shaped by `LatencyStrategy`. For testing only. |
| `NetworkFixedLatency` | `TimeSpan.Zero` | `WithNetworkFixedLatency`, `WithFixedNetworkLatency` | Simulated constant latency added to outgoing packets. For testing only. |
| `LatencyStrategy` | `LatencyStrategy.Gaussian` | `WithNetworkLatency(..., strategy)` | [`LatencyStrategy`](xref:Backdash.Network.LatencyStrategy) used to distribute `NetworkLatency`: `Constant`, `Gaussian` or `ContinuousUniform`. Ignored when both latencies are zero. |
| `ReceiveSocketAddressSize` | `0` | — | Custom receive socket address size, passed to the socket used by the session. |

`Build` also checks that:

- `UdpPacketBufferSize`, `MaxPendingInputs`, `MaxPackageQueue`, `NumberOfSyncRoundTrips`, `MaxSyncRetries`,
  `ConsistencyCheckStoreSize` and all retry/keep-alive/quality-report/resend intervals are positive.
- Latencies, timeouts, `ConsistencyCheckDistance` and `ReceiveSocketAddressSize` are not negative.
- When the disconnect timeout is enabled, `DisconnectNotifyStart` is not greater than `DisconnectTimeout`.

> [!TIP]
> The latency options simulate a slow network on your own machine. See [Network Testing](network_testing.md).

## Time synchronization options

[`TimeSyncOptions`](xref:Backdash.Options.TimeSyncOptions) (`NetcodeOptions.TimeSync`) tunes how the session decides
how many frames a peer that is ahead should wait (reported in
[`INetcodeSessionHandler.TimeSync`](xref:Backdash.INetcodeSessionHandler.TimeSync*)). Use
[`ConfigureTimeSync`](xref:Backdash.NetcodeSessionBuilder%601.ConfigureTimeSync*) to set them.

| Option | Default | Builder method | Description |
|---|---|---|---|
| `FrameWindowSize` | `40` | — | Number of frames used for time synchronization. |
| `MinUniqueFrames` | `10` | — | Number of unique frames. Must not be greater than `FrameWindowSize`. |
| `MinFrameAdvantage` | `3` | — | Minimum frame advantage needed before a wait is recommended. Must not be greater than `MaxFrameAdvantage`. |
| `MaxFrameAdvantage` | `9` | — | Max recommended wait frames. |
| `RequireIdleInput` | `false` | — | Only recommends a wait when the local input has been idle, so the player doesn't miss moves made of input sequences (e.g. motion inputs). |

## Logger options

[`LoggerOptions`](xref:Backdash.Options.LoggerOptions) (`NetcodeOptions.Logger`) controls what is logged and how each
line is formatted. See [Logging and Diagnostics](logging.md) for details and log writers.

| Option | Default | Builder method | Description |
|---|---|---|---|
| `EnabledLevel` | `LogLevel.Warning` (`LogLevel.Information` in a Debug build of Backdash) | `WithLogLevel` | Minimum [`LogLevel`](xref:Backdash.LogLevel) written. |
| `AppendTimestamps` | `true` | — | Prepends the time elapsed since the session logger was created (on `Build`). |
| `TimestampFormat` | `mm\:ss\.fff` | — | Format of the timestamp. |
| `AppendLevel` | `true` | `WithLogLevel(level, appendLevel)` | Prepends a short level name (`trc`, `dbg`, `inf`, `warn`, `err`). |
| `AppendThreadId` | `false` | — | Prepends the managed thread id. |

[`RawLogs()`](xref:Backdash.Options.LoggerOptions.RawLogs*) turns off the timestamp, level and thread id prefixes.

## Services

[`ServicesConfig<TInput>`](xref:Backdash.Options.ServicesConfig%601) replaces the default implementation of the
session dependencies. Every property is optional; `null` means the default is used. Set them with the builder
methods below, all at once with [`WithServices`](xref:Backdash.NetcodeSessionBuilder%601.WithServices*), or with a
delegate in [`ConfigureServices`](xref:Backdash.NetcodeSessionBuilder%601.ConfigureServices*).

| Service | Default | Builder method | Description |
|---|---|---|---|
| `SessionHandler` | A handler that only logs the callbacks | `WithHandler` | Your [`INetcodeSessionHandler`](xref:Backdash.INetcodeSessionHandler) with the game callbacks. It can also be set later with `session.SetHandler`. |
| `ChecksumProvider` | [`Fletcher32ChecksumProvider`](xref:Backdash.Synchronizing.State.Fletcher32ChecksumProvider) | `WithChecksumProvider` | [`IChecksumProvider`](xref:Backdash.Synchronizing.State.IChecksumProvider) that computes the checksum of each saved state. An overload takes a [`ChecksumDelegate`](xref:Backdash.Synchronizing.State.ChecksumDelegate). |
| `StateStore` | [`DefaultStateStore`](xref:Backdash.Synchronizing.State.DefaultStateStore) (sized with `StateSizeHint`) | `WithStateStore` | [`IStateStore`](xref:Backdash.Synchronizing.State.IStateStore) that keeps the saved states used for rollback. See [State Management](state_management.md). |
| `DeterministicRandom` | [`XorShiftRandom<TInput>`](xref:Backdash.Synchronizing.Random.XorShiftRandom%601) | `WithDeterministicRandom` | [`IDeterministicRandom<TInput>`](xref:Backdash.Synchronizing.Random.IDeterministicRandom%601) for in-game random values that stay in sync across peers. |
| `InputListener` | none | `WithInputListener` | [`IInputListener<TInput>`](xref:Backdash.Synchronizing.Input.Confirmed.IInputListener%601) notified of every confirmed input frame. See [Confirmed Inputs](confirmed_inputs.md). |
| `InputComparer` | `EqualityComparer<TInput>.Default` | `WithComparer` | Comparer for `TInput` values. |
| `LogWriter` | [`ConsoleTextLogWriter`](xref:Backdash.Core.ConsoleTextLogWriter) | `WithLogWriter`, `WithFileLogWriter` | [`ILogWriter`](xref:Backdash.Core.ILogWriter) that receives the log lines. See [Logging and Diagnostics](logging.md). |
| `PeerSocketFactory` | UDP socket factory | `WithSocketFactory` | [`IPeerSocketFactory`](xref:Backdash.Network.Client.IPeerSocketFactory) that creates the session socket. See [Custom Transport](custom_transport.md). |
| `Plugin` | none | `UsePlugin` | [`INetcodePlugin`](xref:Backdash.Options.INetcodePlugin) hooked into the session lifetime. See [Plugins](plugins.md). |
| `Random` | `Random.Shared` | — | Non-deterministic `System.Random` used internally, for example for the synchronization handshake numbers and the simulated latency jitter. Not used by the game simulation. |

Most builder methods have a generic overload that creates the service with its parameterless constructor:

```csharp
using Backdash;

var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithHandler(new MySessionHandler())
    .WithChecksumProvider<MyChecksumProvider>()
    .WithInputListener(new MyInputListener())
    .WithFileLogWriter("logs/session.log")
    .Build();
```

## Mode-specific options

The session mode is selected with `ForRemote`, `ForLocal`, `ForSpectator`, `ForReplay`, `ForSyncTest` or
[`WithMode`](xref:Backdash.NetcodeSessionBuilder%601.WithMode*). The default mode is
[`SessionMode.Remote`](xref:Backdash.SessionMode). Remote and local sessions have no extra options. The other modes are
described in [Session Modes](session_modes.md); their options are listed here.

### Spectator

[`SpectatorOptions`](xref:Backdash.Options.SpectatorOptions) is set with `ForSpectator(...)`,
`ConfigureSpectator` or `WithSpectatorOptions`.

| Option | Default | Builder method | Description |
|---|---|---|---|
| `HostAddress` | `IPAddress.Loopback` | `ForSpectator(IPAddress, int)` | IP address of the host to spectate. |
| `HostPort` | `9000` | `ForSpectator(int)`, `ForSpectator(IPAddress, int)` | Port of the host to spectate. |
| `HostEndPoint` | `null` (uses `HostAddress` and `HostPort`) | `ForSpectator(EndPoint)` | Endpoint of the host. When set, it takes precedence over `HostAddress` and `HostPort`. |

```csharp
using System.Net;
using Backdash;

var spectator = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPort(9002)
    .ForSpectator(IPEndPoint.Parse("192.168.0.100:9001"))
    .Build();
```

### Sync test

[`SyncTestOptions<TInput>`](xref:Backdash.Options.SyncTestOptions%601) is set with `ForSyncTest(...)`,
`ConfigureSyncTest` or `WithSyncTestOptions`. Its fluent methods are called on the options instance inside the
delegate.

| Option | Default | Fluent method | Description |
|---|---|---|---|
| `CheckDistanceFrames` | `1` | `CheckDistance` | Number of frames rolled back and re-simulated on every check. Must be positive and less than `PredictionFrames + PredictionFramesOffset` (or `SaveStateCount`, if greater). |
| `ThrowOnDesync` | `true` | `ThrowError` | Throws a `NetcodeException` when a checksum mismatch is found. |
| `LogStateOnDesync` | `true` | `LogState` | Logs both versions of the mismatched state at `Error` level. |
| `StateStringParser` | Built-in plain text parser | `UseJsonStateParser`, `UseStateStringParser` | [`IStateStringParser`](xref:Backdash.Synchronizing.State.IStateStringParser) that turns a state into the text written to the log on desync. |
| `DesyncHandler` | none | `UseDesyncHandler` | [`IStateDesyncHandler`](xref:Backdash.Synchronizing.State.IStateDesyncHandler) called with both states on desync, e.g. to show a diff. |
| `InputProvider` | none | `UseRandomInputProvider`, `UseInputProvider` | [`IInputGenerator<TInput>`](xref:Backdash.Synchronizing.Input.IInputGenerator%601) that generates inputs for the test. |

```csharp
var syncTest = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithHandler(new MySessionHandler())
    .ForSyncTest(options => options
        .CheckDistance(4)
        .UseRandomInputProvider()
        .UseJsonStateParser())
    .Build();
```

> [!NOTE]
> The `UseJsonStateParser()` overloads that take `JsonSerializerOptions` rely on reflection and are not trim/AOT safe.
> Use the `UseJsonStateParser(JsonTypeInfo)` overload in trimmed or Native AOT builds.

### Replay

[`SessionReplayOptions<TInput>`](xref:Backdash.Options.SessionReplayOptions%601) is set with `ForReplay(...)`,
`ConfigureReplay` or `WithReplayTestOptions`.

| Option | Default | Fluent method | Description |
|---|---|---|---|
| `InputProvider` | none (nothing to replay) | `WithInputsFile`, `WithInputs`, `WithInputProvider`, `UseInputProvider` | [`IInputProvider<TInput>`](xref:Backdash.Synchronizing.Input.Confirmed.IInputProvider%601) with the confirmed inputs to replay. `WithInputs` accepts a sequence of `ConfirmedInputs<TInput>` or the bytes saved from the input history. |
| `ReplayController` | A new [`SessionReplayControl`](xref:Backdash.Synchronizing.SessionReplayControl) | — | Controller used to pause, resume or play the replay backwards. Exposed by the session as `ReplayController`. |

```csharp
var replay = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithPlayerCount(2)
    .ForReplay(options => options.WithInputsFile("match.inputs"))
    .Build();
```

The replay must use the same input type, serializer, endianness and number of players as the recorded session.
