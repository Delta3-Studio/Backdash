using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Backdash.Network.Client;

/// <summary>
///     Sends a message through a message based transport.
/// </summary>
/// <param name="recipient">The recipient address (the <see cref="EndPoint.Serialize" /> of its endpoint).</param>
/// <param name="payload">The message data. Copy it if it is used after the call returns.</param>
public delegate void MessageSender(SocketAddress recipient, ReadOnlySpan<byte> payload);

/// <summary>
///     When the messages sent by a <see cref="MessagePeerSocket" /> reach its <see cref="MessageSender" />.
/// </summary>
public enum MessageSendMode : byte
{
    /// <summary>
    ///     The sender is called right away, from the session network thread.
    ///     The transport must be thread-safe.
    /// </summary>
    Immediate,

    /// <summary>
    ///     The messages are queued, and the sender is only called by <see cref="MessagePeerSocket.FlushSends" />,
    ///     on the thread calling it. For transports that must be called from a specific thread (e.g. the game thread).
    /// </summary>
    Queued,
}

/// <summary>
///     Options for <see cref="MessagePeerSocket" />.
/// </summary>
public sealed record MessagePeerSocketOptions
{
    /// <summary>
    ///     Address family of the socket and its addresses. Defaults to <see cref="AddressFamily.Unspecified" />.
    /// </summary>
    public AddressFamily AddressFamily { get; init; } = AddressFamily.Unspecified;

    /// <summary>
    ///     When the sent messages reach the <see cref="MessageSender" />. Defaults to <see cref="MessageSendMode.Immediate" />.
    /// </summary>
    public MessageSendMode SendMode { get; init; } = MessageSendMode.Immediate;

    /// <summary>
    ///     Maximum number of received messages waiting to be read. When full, new messages are dropped.
    /// </summary>
    public int ReceiveQueueCapacity { get; init; } = 256;

    /// <summary>
    ///     Maximum number of messages waiting for <see cref="MessagePeerSocket.FlushSends" />
    ///     (<see cref="MessageSendMode.Queued" /> only). When full, new messages are dropped.
    /// </summary>
    public int SendQueueCapacity { get; init; } = 256;

    /// <summary>
    ///     Creates the <see cref="EndPoint" /> of a received address, used by
    ///     <see cref="MessagePeerSocket.ReceiveAsync" />. Usually <c>address => template.Create(address)</c>.
    /// </summary>
    public Func<SocketAddress, EndPoint>? EndPointFactory { get; init; }
}

/// <summary>
///     <see cref="IPeerSocket" /> for any message based transport (relay services, platform networking APIs, etc.).
/// </summary>
/// <remarks>
///     <para>
///         The transport sends the messages from a <see cref="MessageSender" />, and hands the messages it receives
///         to <see cref="TryPush(SocketAddress, ReadOnlySpan{byte})" />. Any <see cref="EndPoint" /> type can be used
///         to address the peers, as long as its <see cref="EndPoint.Serialize" /> is stable.
///     </para>
///     <para>
///         The messages are datagrams: they may be lost, but must not be merged or split by the transport.
///     </para>
/// </remarks>
/// <example>
///     <code>
///     MessagePeerSocket socket = new(port, (to, data) => transport.Send(MyEndPoint.From(to), data));
///     transport.OnMessage += (from, data) => socket.TryPush(from, data);
///     builder.WithSocketFactory((_, _) => socket);
///     </code>
/// </example>
public sealed class MessagePeerSocket : IPeerSocket
{
    readonly MessageSender sender;
    readonly MessagePeerSocketOptions options;
    readonly Channel<Message> received;
    readonly Channel<Message>? sendQueue;
    readonly ConcurrentQueue<Message> pool = new();

    long droppedReceivedMessages;
    long droppedSentMessages;
    volatile bool closed;

    /// <summary>
    ///     Initializes a new instance of the <see cref="MessagePeerSocket" /> class.
    /// </summary>
    /// <param name="port">Socket port, as reported to the session.</param>
    /// <param name="sender">Sends a message through the transport.</param>
    /// <param name="options">Socket options.</param>
    public MessagePeerSocket(int port, MessageSender sender, MessagePeerSocketOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(sender);
        options ??= new();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.ReceiveQueueCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.SendQueueCapacity);

        Port = port;
        this.sender = sender;
        this.options = options;

        received = Channel.CreateBounded<Message>(new BoundedChannelOptions(options.ReceiveQueueCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
        });

        if (options.SendMode is MessageSendMode.Queued)
            sendQueue = Channel.CreateBounded<Message>(new BoundedChannelOptions(options.SendQueueCapacity)
            {
                SingleReader = true,
                SingleWriter = false,
                FullMode = BoundedChannelFullMode.Wait,
            });
    }

    /// <inheritdoc />
    public int Port { get; }

    /// <inheritdoc />
    public AddressFamily AddressFamily => options.AddressFamily;

    /// <summary>
    ///     Number of received messages that were dropped: the receive queue was full, or the message did not fit
    ///     in the receive buffer.
    /// </summary>
    public long DroppedReceivedMessages => Interlocked.Read(ref droppedReceivedMessages);

    /// <summary>
    ///     Number of sent messages dropped because the send queue was full (<see cref="MessageSendMode.Queued" />).
    /// </summary>
    public long DroppedSentMessages => Interlocked.Read(ref droppedSentMessages);

    /// <summary>
    ///     Number of messages waiting for <see cref="FlushSends" />.
    /// </summary>
    public int PendingSends => sendQueue?.Reader.Count ?? 0;

    /// <summary>
    ///     Hands a message received by the transport to the session. Thread-safe.
    /// </summary>
    /// <param name="from">The sender address (the <see cref="EndPoint.Serialize" /> of its endpoint).</param>
    /// <param name="payload">The message data. It is copied.</param>
    /// <returns><see langword="false" /> if the message was dropped (socket closed or receive queue full).</returns>
    public bool TryPush(SocketAddress from, ReadOnlySpan<byte> payload)
    {
        ArgumentNullException.ThrowIfNull(from);
        if (closed)
            return false;

        var message = Rent(from, payload);
        if (received.Writer.TryWrite(message))
            return true;

        Return(message);
        Interlocked.Increment(ref droppedReceivedMessages);
        return false;
    }

    /// <inheritdoc cref="TryPush(SocketAddress, ReadOnlySpan{byte})" />
    /// <remarks>Serializes <paramref name="from" /> on every call: prefer passing a cached address.</remarks>
    public bool TryPush(EndPoint from, ReadOnlySpan<byte> payload)
    {
        ArgumentNullException.ThrowIfNull(from);
        return TryPush(from.Serialize(), payload);
    }

    /// <summary>
    ///     Sends the queued messages through the <see cref="MessageSender" />, on the calling thread
    ///     (<see cref="MessageSendMode.Queued" /> only).
    /// </summary>
    /// <returns>The number of messages sent.</returns>
    public int FlushSends()
    {
        if (sendQueue is null)
            return 0;

        var count = 0;
        while (sendQueue.Reader.TryRead(out var message))
            try
            {
                sender(message.Address, message.Payload);
                count++;
            }
            finally
            {
                Return(message);
            }

        return count;
    }

    /// <summary>
    ///     Receives a message into the buffer, and writes the sender in <paramref name="address" />.
    /// </summary>
    /// <param name="buffer">The buffer for the received data.</param>
    /// <param name="address">
    ///     Updated with the sender address. Its size must be the size of the serialized endpoints
    ///     (see <see cref="Options.ProtocolOptions.ReceiveSocketAddressSize" />): socket addresses are only equal
    ///     when their sizes are.
    /// </param>
    /// <param name="cancellationToken">Cancellation token to cancel the operation.</param>
    /// <exception cref="InvalidOperationException">The size of <paramref name="address" /> is wrong.</exception>
    [AsyncMethodBuilder(typeof(PoolingAsyncValueTaskMethodBuilder<>))]
    public async ValueTask<int> ReceiveFromAsync(
        Memory<byte> buffer, SocketAddress address, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(address);

        while (true)
        {
            var message = await ReadAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (message.Length > buffer.Length)
                {
                    Interlocked.Increment(ref droppedReceivedMessages);
                    continue;
                }

                // copying into a bigger address would never match the peer addresses
                if (address.Buffer.Length != message.Address.Size)
                    throw new InvalidOperationException(
                        $"The receive address has {address.Buffer.Length} bytes, but the sender address has " +
                        $"{message.Address.Size}. Set ProtocolOptions.{nameof(Options.ProtocolOptions.ReceiveSocketAddressSize)} " +
                        $"to {message.Address.Size}.");

                Copy(message.Address, address);
                message.Payload.CopyTo(buffer.Span);
                return message.Length;
            }
            finally
            {
                Return(message);
            }
        }
    }

    /// <inheritdoc />
    /// <exception cref="NotSupportedException"><see cref="MessagePeerSocketOptions.EndPointFactory" /> is not set.</exception>
    public async ValueTask<SocketReceiveFromResult> ReceiveAsync(
        Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var factory = options.EndPointFactory ?? throw new NotSupportedException(
            $"{nameof(MessagePeerSocketOptions.EndPointFactory)} is required by {nameof(ReceiveAsync)}");

        while (true)
        {
            var message = await ReadAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (message.Length > buffer.Length)
                {
                    Interlocked.Increment(ref droppedReceivedMessages);
                    continue;
                }

                SocketAddress address = new(AddressFamily, message.Address.Size);
                Copy(message.Address, address);
                message.Payload.CopyTo(buffer.Span);

                return new()
                {
                    ReceivedBytes = message.Length,
                    RemoteEndPoint = factory(address),
                };
            }
            finally
            {
                Return(message);
            }
        }
    }

    /// <inheritdoc />
    public ValueTask<int> SendToAsync(
        ReadOnlyMemory<byte> buffer, SocketAddress socketAddress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(socketAddress);

        if (closed)
            return ValueTask.FromException<int>(new ObjectDisposedException(nameof(MessagePeerSocket)));

        if (sendQueue is null)
            try
            {
                sender(socketAddress, buffer.Span);
                return ValueTask.FromResult(buffer.Length);
            }
            catch (Exception e)
            {
                return ValueTask.FromException<int>(e);
            }

        var message = Rent(socketAddress, buffer.Span);
        if (!sendQueue.Writer.TryWrite(message))
        {
            // like a lost datagram: the protocol already retries
            Return(message);
            Interlocked.Increment(ref droppedSentMessages);
        }

        return ValueTask.FromResult(buffer.Length);
    }

    /// <inheritdoc />
    public ValueTask<int> SendToAsync(
        ReadOnlyMemory<byte> buffer, EndPoint remoteEndPoint, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(remoteEndPoint);
        return SendToAsync(buffer, remoteEndPoint.Serialize(), cancellationToken);
    }

    /// <inheritdoc />
    public void Close()
    {
        if (closed) return;
        closed = true;
        received.Writer.TryComplete();
        sendQueue?.Writer.TryComplete();
    }

    /// <inheritdoc />
    public void Dispose() => Close();

    async ValueTask<Message> ReadAsync(CancellationToken cancellationToken)
    {
        var reader = received.Reader;
        while (true)
        {
            if (reader.TryRead(out var message))
                return message;

            if (!await reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false))
                throw new ObjectDisposedException(nameof(MessagePeerSocket));
        }
    }

    /// <summary>
    ///     Copies a socket address. Socket addresses are only equal when their buffers have the same size,
    ///     so <paramref name="target" /> must have the size of <paramref name="source" />.
    /// </summary>
    static void Copy(SocketAddress source, SocketAddress target) =>
        source.Buffer.Span[..source.Size].CopyTo(target.Buffer.Span);

    Message Rent(SocketAddress address, ReadOnlySpan<byte> payload)
    {
        if (!pool.TryDequeue(out var message))
            message = new();

        message.Set(address, payload);
        return message;
    }

    void Return(Message message) => pool.Enqueue(message);

    sealed class Message
    {
        byte[] data = [];

        public SocketAddress Address { get; private set; } = null!;
        public int Length { get; private set; }
        public ReadOnlySpan<byte> Payload => data.AsSpan(0, Length);

        public void Set(SocketAddress address, ReadOnlySpan<byte> payload)
        {
            // the addresses keep the exact size of the original, so they are equal to it
            if (Address is null || Address.Buffer.Length != address.Size)
                Address = new(address.Family, address.Size);

            Copy(address, Address);

            if (data.Length < payload.Length)
                data = new byte[Math.Max(payload.Length, 256)];

            payload.CopyTo(data);
            Length = payload.Length;
        }
    }
}
