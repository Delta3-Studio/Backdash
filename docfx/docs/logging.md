# Logging and Diagnostics

Backdash writes its own diagnostic log: connection handshakes, disconnections, rollbacks, prediction limits, consistency
check failures, socket errors, and more. Each session has a logger configured by two things:

- [`LoggerOptions`](xref:Backdash.Options.LoggerOptions) (`NetcodeOptions.Logger`) choose **what** is logged and how each
  line is formatted.
- An [`ILogWriter`](xref:Backdash.Core.ILogWriter) (`ServicesConfig<TInput>.LogWriter`) chooses **where** the lines go.
  The default writes to the console.

## Log levels

[`LogLevel`](xref:Backdash.LogLevel) values, from most to least verbose:

| Level | Prefix | What Backdash logs at this level |
|---|---|---|
| `Trace` | `trc` | The most detailed messages, e.g. every confirmed frame pushed to an input listener and every matching checksum in a sync test. |
| `Debug` | `dbg` | Step-by-step protocol and simulation flow: sync requests, consistency check requests and replies, rollbacks (`Catching up. rolling back N frames`), frame boundaries, player disconnection steps. |
| `Information` | `inf` | General flow: players added, synchronization progress, keep-alive packets, time sync adjustments, shutdown. Fairly chatty. |
| `Warning` | `warn` | Unexpected but recoverable events: a peer stopped sending packets, input rejected at the prediction barrier, invalid or dropped messages, socket errors, missing checksums. |
| `Error` | `err` | Failures: state checksum mismatches, consistency check timeouts, socket send/receive errors, exceptions from plugins, state desyncs in sync tests. |
| `None` | — | Nothing is logged. |

A message is written when its level is greater than or equal to `EnabledLevel`. The default `EnabledLevel` is
`LogLevel.Warning` (`LogLevel.Information` when Backdash itself is compiled in Debug configuration; the NuGet package is
a Release build).

Set the level with [`WithLogLevel`](xref:Backdash.NetcodeSessionBuilder%601.WithLogLevel*):

```csharp
using Backdash;

var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithLogLevel(LogLevel.Debug)
    .Build();
```

`WithLogLevel` has a second parameter, `appendLevel` (default `true`), that sets
[`LoggerOptions.AppendLevel`](xref:Backdash.Options.LoggerOptions.AppendLevel).

To disable logging completely, use `LogLevel.None`.

## Log format

By default each line looks like `00:12.345 warn: <message>`. Use
[`ConfigureLogger`](xref:Backdash.NetcodeSessionBuilder%601.ConfigureLogger*) to change the format:

| Option | Default | Description |
|---|---|---|
| `EnabledLevel` | `LogLevel.Warning` | Minimum level written. |
| `AppendTimestamps` | `true` | Prepends the time elapsed since the session logger was created (on `Build`). |
| `TimestampFormat` | `mm\:ss\.fff` | `TimeSpan` format string of the timestamp. |
| `AppendLevel` | `true` | Prepends the short level name (`trc`, `dbg`, `inf`, `warn`, `err`). |
| `AppendThreadId` | `false` | Prepends the managed thread id, as `[id]`. |

```csharp
using Backdash;

var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .ConfigureLogger(logger =>
    {
        logger.EnabledLevel = LogLevel.Information;
        logger.AppendThreadId = true;
        logger.TimestampFormat = @"hh\:mm\:ss\.fff";
    })
    .Build();
```

[`RawLogs()`](xref:Backdash.Options.LoggerOptions.RawLogs*) removes the timestamp, level and thread id, leaving only the
message. This is useful when the destination adds its own metadata, like an engine console:

```csharp
.ConfigureLogger(logger => logger.RawLogs())
```

> [!NOTE]
> `WithLogLevel` always sets `AppendLevel` (to `true` unless you pass `appendLevel: false`). If you call `RawLogs()`
> and also want to set the level, call `WithLogLevel(level, appendLevel: false)` or set `EnabledLevel` inside
> `ConfigureLogger`.

## Log writers

The log writer receives each formatted line through
[`ILogWriter.Write(LogLevel level, char[] chars, int size)`](xref:Backdash.Core.ILogWriter.Write*). Backdash ships
these writers:

| Writer | Builder method | Description |
|---|---|---|
| [`ConsoleTextLogWriter`](xref:Backdash.Core.ConsoleTextLogWriter) | default | Writes to `Console.Out`. |
| [`FileTextLogWriter`](xref:Backdash.Core.FileTextLogWriter) | `WithFileLogWriter` | Writes to a file. |
| Delegate writer | `WithLogWriter(Action<LogLevel, string>)` | Calls your delegate with the level and the line as a `string`. |
| [`TextLogWriter`](xref:Backdash.Core.TextLogWriter) | — | Abstract base class for writers backed by any `TextWriter`. |

Set any writer with [`WithLogWriter`](xref:Backdash.NetcodeSessionBuilder%601.WithLogWriter*), or with
`ConfigureServices(s => s.LogWriter = ...)`.

### File

[`WithFileLogWriter(string? filename = null, bool append = true)`](xref:Backdash.NetcodeSessionBuilder%601.WithFileLogWriter*)
logs to a file:

```csharp
var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithLogLevel(LogLevel.Debug)
    .WithFileLogWriter("logs/{{proc_id}}_{{timestamp}}.log", append: false)
    .Build();
```

- The file name supports two placeholders: `{{proc_id}}` (the process id) and `{{timestamp}}` (UTC time when the file
  is opened, as `yyyyMMddhhmmss`).
- When no name is given, `{{proc_id}}_{{timestamp}}.log` is used, in the current directory.
- Missing directories are created.
- `append: false` overwrites an existing file.
- The stream is flushed on every line.

> [!TIP]
> When you run several peers on the same machine, use `{{proc_id}}` in the file name so each process writes its own
> log. Comparing the logs of two peers side by side is the fastest way to see what happened during a desync or a
> disconnection.

### Delegate

To forward the log to an engine or another logging library, pass a delegate:

```csharp
var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithLogWriter((level, message) =>
    {
        if (level >= LogLevel.Error)
            MyEngine.LogError(message);
        else
            MyEngine.Log(message);
    })
    .Build();
```

The delegate writer allocates a `string` per line and calls the delegate inside a lock, so it may be called from the
session's background threads.

### Custom writer

Implement [`ILogWriter`](xref:Backdash.Core.ILogWriter) to avoid the string allocation or to control buffering.
`chars` is a pooled buffer that is only valid during the call; copy what you need before returning.

```csharp
using Backdash;
using Backdash.Core;

public sealed class MyLogWriter : ILogWriter
{
    readonly Lock locker = new();

    public void Write(LogLevel level, char[] chars, int size)
    {
        lock (locker)
        {
            ReadOnlySpan<char> line = chars.AsSpan(0, size);
            // write the line somewhere
        }
    }

    public void Dispose()
    {
        // release the output
    }
}

var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithLogWriter(new MyLogWriter()) // or .WithLogWriter<MyLogWriter>()
    .Build();
```

To write to a `TextWriter`, inherit [`TextLogWriter`](xref:Backdash.Core.TextLogWriter) and override its
`TextWriter` property instead; it already handles locking and disposal.

> [!WARNING]
> `Write` can be called from multiple threads (the game loop and the session background tasks). Make it thread-safe.
> The writer may also be disposed when its session is disposed, so don't share one writer instance between sessions
> unless it tolerates that.

> [!NOTE]
> Each log line is formatted into a fixed-size buffer (256 bytes in Release builds of Backdash, 1024 in Debug), so very
> long messages are truncated.

## Network statistics

Network statistics are not written to the log, but they help to diagnose connection problems. Each
[`NetcodePlayer`](xref:Backdash.NetcodePlayer) has a
[`NetworkStats`](xref:Backdash.NetcodePlayer.NetworkStats) ([`PeerNetworkStats`](xref:Backdash.PeerNetworkStats))
with the ping, frame advantage, pending input count and last acknowledged frame. Refresh it with
[`session.UpdateNetworkStats(player)`](xref:Backdash.INetcodeSession.UpdateNetworkStats*), or enable
[`WithPlayerStats()`](xref:Backdash.NetcodeSessionBuilder%601.WithPlayerStats*) to have remote players updated on every
frame.

Package traffic statistics (`Send` and `Received`: package count, packages per second, total bytes and bandwidth) are
only collected when enabled with
[`WithNetworkPackageStats()`](xref:Backdash.NetcodeSessionBuilder%601.WithNetworkPackageStats*). They are recalculated
every `ProtocolOptions.NetworkPackageStatsInterval` (1 second by default).

```csharp
var session = RollbackNetcode
    .WithInputType<MyGameInput>()
    .WithNetworkPackageStats()
    .WithPlayerStats()
    .ForRemote()
    .Build();

// later, e.g. in a debug overlay
var stats = remotePlayer.NetworkStats;
Console.WriteLine($"ping: {stats.Ping:F0}ms, sent: {stats.Send.PackagesPerSecond:F1} pkg/s");
```

## Debugging with logs

### Connection problems

Use `LogLevel.Information` or `LogLevel.Debug` while players connect. Look for:

- Sync request and synchronization progress messages: if the handshake never completes, the session raises
  `PeerEvent.SynchronizationFailure` after `ProtocolOptions.MaxSyncRetries` retries. Check that both peers use the
  right IP addresses and ports and that the UDP port is not blocked.
- `Ignoring sync request from unknown endpoint`: a packet came from a peer that belongs to a different session (for
  example, a peer that restarted).
- `endpoint has stopped receiving packets for ...`: printed at `Warning` level when the
  [connection is interrupted](connection_events.md) and when the peer is disconnected. Tune the timing with
  `DisconnectNotifyStart` and `DisconnectTimeout` (see [Configuration](configuration.md#protocol-options)).
- `Socket send error` / `Socket rcv error`: problems with the socket itself.

### Desyncs

- In remote sessions, the consistency check compares state checksums between peers. A mismatch is logged at `Error`
  level (`Invalid remote checksum on frame N`) and raises `PeerEvent.ChecksumMismatch`. A check that does not succeed
  within `ConsistencyCheckTimeout` is also logged at `Error` level, and the peer is disconnected.
- In a [sync test session](session_modes.md), a mismatch logs `Checksum for frame N does NOT match` at `Error` level,
  followed by both versions of the state when `LogStateOnDesync` is `true`. Use `UseJsonStateParser()` (or a custom
  `IStateStringParser`) to log the state as readable JSON, then diff the two dumps to find the field that is not
  deterministic.
- At `Debug` level you also see each rollback and its length, which helps to correlate a desync with the frames
  that were re-simulated.

See [Troubleshooting](troubleshooting.md) for common causes of desyncs.

### Prediction barrier

`Rejecting input for frame N from emulator: reached prediction barrier` (logged at `Warning`, then at `Information`
while it continues) means the session already predicted `PredictionFrames` frames without receiving remote input, so
`AddLocalInput` returns `ResultCode.PredictionThreshold`. This is normal for short network hiccups. If it happens often,
check the ping in the network stats, and consider raising input delay or `PredictionFrames`.

> [!TIP]
> Debug and Trace levels produce a lot of output. Enable them together with a file writer, and only while you
> investigate a problem: formatting is skipped when a level is disabled, so a high `EnabledLevel` keeps logging cheap.
