using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Bson.Serialization;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace MDBNavigator.Providers.MongoDb.Tests
{
    // A MongoDB server that does what a real one never would: says nothing, never ends a list, sends bytes that make no sense. Just enough of
    // the protocol for the driver to connect without a user: hello and buildInfo as MongoDB 8.0 answers them, everything else by the test.
    // Nothing here waits for anything but the driver, and Dispose ends it all; the test's own waits have a limit (MongoTesting.InTime).
    internal sealed class FakeMongoServer : IAsyncDisposable
    {
        private const int QueryOpcode = 2004;
        private const int ReplyOpcode = 1;
        private const int MessageOpcode = 2013;

        // What Answer gives for a server that says nothing, and for one that hangs up.
        internal static readonly byte[] Silence = [];
        internal static readonly byte[] HangUp = [0];

        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly Task _accepting;
        private readonly ConcurrentBag<Task> _conversations = [];

        internal FakeMongoServer()
        {
            _listener.Start();
            _accepting = AcceptAsync();
        }

        internal int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        // The answer to a command other than hello and buildInfo, as the bytes of its document.
        internal Func<BsonDocument, byte[]> Answer { get; init; } = _ => Ok();

        // As MongoDB 8.0.
        internal Func<byte[]> Hello { get; set; } = () => HelloOf(25);

        // Sends its answers byte by byte, with a pause after each: never silent, and never done.
        internal bool Drips { get; set; }

        internal Func<byte[]> BuildInfo { get; init; } = () => new BsonDocument { { "version", "8.0.4" }, { "ok", 1.0 } }.ToBson();

        // The names of the commands that arrived, without hello.
        internal ConcurrentQueue<string> Commands { get; } = [];

        internal static byte[] Ok(params BsonElement[] elements) => new BsonDocument(elements.AsEnumerable()) { { "ok", 1.0 } }.ToBson();

        internal static byte[] Error(int code, string message) => new BsonDocument { { "ok", 0.0 }, { "errmsg", message }, { "code", code } }.ToBson();

        // The answer of a command with a cursor. id 0: there is nothing more.
        internal static byte[] Cursor(BsonDocument command, long id, IEnumerable<BsonDocument> documents)
            => Ok(new BsonElement("cursor", new BsonDocument
            {
                { command.GetElement(0).Name == "getMore" ? "nextBatch" : "firstBatch", new BsonArray(documents) }, { "id", id }, { "ns", command["$db"].AsString + ".films" }
            }));

        internal static byte[] HelloOf(int wireVersion) => new BsonDocument
        {
            // The connection's number: without it the driver asks for it with another command.
            { "connectionId", 1 }, { "ismaster", true }, { "isWritablePrimary", true }, { "helloOk", true }, { "maxBsonObjectSize", 16777216 }, { "maxMessageSizeBytes", 48000000 }, { "maxWriteBatchSize", 100000 },
            { "logicalSessionTimeoutMinutes", 30 }, { "minWireVersion", 0 }, { "maxWireVersion", wireVersion }, { "ok", 1.0 }
        }.ToBson();

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    _conversations.Add(TalkAsync(await _listener.AcceptTcpClientAsync(_stop.Token)));
                }
            }
            catch (Exception ex) when (_stop.IsCancellationRequested && ex is OperationCanceledException or SocketException or InvalidOperationException)
            {
                // Disposed; an InvalidOperationException when that was right after a connection had come.
            }
        }

        private async Task TalkAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var header = new byte[16];
                    while (true)
                    {
                        await stream.ReadExactlyAsync(header, _stop.Token);
                        var size = BinaryPrimitives.ReadInt32LittleEndian(header);
                        var opcode = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(12));
                        if (opcode is not (QueryOpcode or MessageOpcode))
                        {
                            // A TLS handshake: hang up, as a MongoDB server without TLS does.
                            return;
                        }
                        var body = new byte[size - header.Length];
                        await stream.ReadExactlyAsync(body, _stop.Token);
                        var answer = AnswerTo(CommandIn(body, opcode));
                        if (answer == HangUp)
                        {
                            return;
                        }
                        if (answer != Silence)
                        {
                            await SendAsync(stream, Message(header.AsSpan(4, 4), opcode, answer));
                        }
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
                {
                    // The driver has gone, or this server was disposed.
                }
            }
        }

        private async Task SendAsync(NetworkStream stream, byte[] message)
        {
            if (!Drips)
            {
                await stream.WriteAsync(message, _stop.Token);
                return;
            }
            foreach (var part in message.Chunk(1))
            {
                await stream.WriteAsync(part, _stop.Token);
                await Task.Delay(50, _stop.Token);
            }
        }

        private byte[] AnswerTo(BsonDocument command)
        {
            var name = command.GetElement(0).Name;
            if (name is "isMaster" or "ismaster" or "hello")
            {
                return Hello();
            }
            Commands.Enqueue(name);
            return name == "buildInfo" ? BuildInfo() : Answer(command);
        }

        private static BsonDocument CommandIn(byte[] body, int opcode)
        {
            // OP_MSG: flags, the kind of the section, the document. OP_QUERY, which only the first hello is: flags, the collection's name, two numbers.
            var start = opcode == MessageOpcode ? 5 : Array.IndexOf(body, (byte)0, 4) + 9;
            using var reader = new BsonBinaryReader(new MemoryStream(body, start, body.Length - start));
            return BsonSerializer.Deserialize<BsonDocument>(reader);
        }

        private static byte[] Message(ReadOnlySpan<byte> requestId, int opcode, byte[] document)
        {
            // The rest of an OP_REPLY: flags, cursor id, where it starts, how many. Of an OP_MSG: flags and the kind of the section.
            var extra = opcode == QueryOpcode ? 20 : 5;
            var message = new byte[16 + extra + document.Length];
            BinaryPrimitives.WriteInt32LittleEndian(message, message.Length);
            requestId.CopyTo(message.AsSpan(8));
            BinaryPrimitives.WriteInt32LittleEndian(message.AsSpan(12), opcode == QueryOpcode ? ReplyOpcode : MessageOpcode);
            if (opcode == QueryOpcode)
            {
                message[32] = 1;
            }
            document.CopyTo(message, 16 + extra);
            return message;
        }

        public async ValueTask DisposeAsync()
        {
            await _stop.CancelAsync();
            _listener.Dispose();
            await _accepting;
            await Task.WhenAll(_conversations);
            _stop.Dispose();
        }
    }
}
