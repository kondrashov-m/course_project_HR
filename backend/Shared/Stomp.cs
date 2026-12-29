using System.Net.Sockets;
using System.Text;

namespace Hr.Shared;

public sealed class Stomp : IDisposable
{
    private const int MaxBody = 1024 * 1024;
    private readonly TcpClient _client;
    private readonly NetworkStream _output;
    private readonly BufferedStream _input;
    private readonly byte[] _byte = new byte[1];

    private Stomp(TcpClient client)
    {
        _client = client;
        _output = client.GetStream();
        _input = new BufferedStream(_output);
    }

    public static async Task<Stomp> ConnectAsync(string host, int port, string user, string password, CancellationToken ct)
    {
        var client = new TcpClient();
        try
        {
            await client.ConnectAsync(host, port, ct);
            var connection = new Stomp(client);
            await connection.WriteAsync("CONNECT", new() {
                ["accept-version"] = "1.2", ["host"] = "/", ["login"] = user, ["passcode"] = password
            }, [], ct);
            var frame = await connection.ReadAsync(ct);
            if (frame.Command != "CONNECTED" || frame.Headers.GetValueOrDefault("version") != "1.2")
                throw new IOException("STOMP 1.2 connection was not established");
            return connection;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    public async Task WriteAsync(string command, Dictionary<string,string> headers, byte[] body,
        CancellationToken ct)
    {
        var prefix = new StringBuilder(command).Append('\n');
        foreach (var (key,value) in headers)
        {
            if (command == "CONNECT" && (key.IndexOfAny(['\n','\r','\0']) >= 0 ||
                value.IndexOfAny(['\n','\r','\0']) >= 0))
                throw new ArgumentException("STOMP credentials must not contain control characters");
            prefix.Append(command == "CONNECT" ? key : Escape(key)).Append(':')
                .Append(command == "CONNECT" ? value : Escape(value)).Append('\n');
        }

        prefix.Append("content-length:").Append(body.Length).Append("\n\n");
        await _output.WriteAsync(Encoding.UTF8.GetBytes(prefix.ToString()), ct);
        await _output.WriteAsync(body, ct);
        await _output.WriteAsync(new byte[] { 0 }, ct);
    }

    public async Task<StompFrame> ReadAsync(CancellationToken ct)
    {
        string command;
        do { command = await LineAsync(ct); } while (command.Length == 0);

        var headers = new Dictionary<string,string>(StringComparer.Ordinal);
        for (string line = await LineAsync(ct); line.Length != 0; line = await LineAsync(ct))
        {
            int separator = line.IndexOf(':');
            if (separator <= 0 || headers.Count >= 64) throw new IOException("Malformed STOMP headers");
            string key = line[..separator], value = line[(separator + 1)..];
            headers.TryAdd(Unescape(key), Unescape(value));
        }

        byte[] body;
        if (headers.TryGetValue("content-length", out string? length))
        {
            if (!int.TryParse(length, out int size) || size is < 0 or > MaxBody)
                throw new IOException("Invalid STOMP content-length");
            body = new byte[size];
            await _input.ReadExactlyAsync(body, ct);
            if (await ByteAsync(ct) != 0) throw new IOException("Missing STOMP frame terminator");
        }
        else
        {
            using var parts = new MemoryStream();
            for (byte value = await ByteAsync(ct); value != 0; value = await ByteAsync(ct))
            {
                if (parts.Length >= MaxBody) throw new IOException("STOMP body too large");
                parts.WriteByte(value);
            }
            body = parts.ToArray();
        }

        if (command == "ERROR") throw new IOException("RabbitMQ returned a STOMP error");
        return new(command, headers, body);
    }

    private async Task<byte> ByteAsync(CancellationToken ct)
    {
        if (await _input.ReadAsync(_byte, ct) == 0) throw new EndOfStreamException();
        return _byte[0];
    }

    private async Task<string> LineAsync(CancellationToken ct)
    {
        using var bytes = new MemoryStream();
        for (byte value = await ByteAsync(ct); value != 10; value = await ByteAsync(ct))
        {
            if (value == 0 || bytes.Length > 8192) throw new IOException("Malformed STOMP header");
            bytes.WriteByte(value);
        }
        return Encoding.UTF8.GetString(bytes.ToArray()).TrimEnd('\r');
    }

    private static string Escape(string value) =>
        value.Replace("\\", "\\\\").Replace("\r", "\\r").Replace("\n", "\\n").Replace(":", "\\c");

    private static string Unescape(string value)
    {
        var result = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            char current = value[i];
            if (current != '\\') { result.Append(current); continue; }
            if (++i == value.Length) throw new IOException("Invalid STOMP escape");
            result.Append(value[i] switch {
                '\\' => '\\', 'r' => '\r', 'n' => '\n', 'c' => ':',
                _ => throw new IOException("Invalid STOMP escape")
            });
        }
        return result.ToString();
    }

    public void Dispose()
    {
        _input.Dispose();
        _client.Dispose();
    }
}

public record StompFrame(string Command, Dictionary<string,string> Headers, byte[] Body);
