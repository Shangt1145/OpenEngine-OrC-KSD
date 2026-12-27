using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Kards.Ui.OrcxBridge;

/// <summary>局域网可连接地址（供主机界面显示 IP:端口）。</summary>
public static class OrcxNetAddresses
{
    public static IReadOnlyList<string> LanEndpoints(int port)
    {
        var list = new List<string>();
        try
        {
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up) { continue; }
                if (nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) { continue; }
                foreach (var ua in nic.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) { continue; }
                    if (IPAddress.IsLoopback(ua.Address)) { continue; }
                    list.Add($"{ua.Address}:{port}");
                }
            }
        }
        catch { /* 取不到网卡信息时退回回环地址 */ }
        if (list.Count == 0) { list.Add($"127.0.0.1:{port}"); }
        return list.Distinct(StringComparer.Ordinal).ToList();
    }
}

/// <summary>
/// 联机 TCP 连接：每行一条 JSON 消息（NDJSON，UTF-8）。读循环与写出队列分离，任意线程可安全 <see cref="Send"/>。
/// </summary>
internal sealed class OrcxNetConnection : IAsyncDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly StreamReader _reader;
    private readonly Channel<string> _outbound = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Task _writeLoop;
    private int _disposed;

    public OrcxNetConnection(TcpClient client)
    {
        _client = client;
        try { _client.NoDelay = true; } catch { }
        _stream = client.GetStream();
        _reader = new StreamReader(_stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false, bufferSize: 16 * 1024, leaveOpen: true);
        _writeLoop = Task.Run(WriteLoopAsync);
    }

    public string? RemoteEndPoint
    {
        get
        {
            try { return _client.Client.RemoteEndPoint?.ToString(); }
            catch { return null; }
        }
    }

    public void Send(JsonObject message)
    {
        if (Volatile.Read(ref _disposed) != 0) { return; }
        var line = message.ToJsonString(OrcxNetJson.Options);
        _outbound.Writer.TryWrite(line);
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            await foreach (var line in _outbound.Reader.ReadAllAsync().ConfigureAwait(false))
            {
                var bytes = Encoding.UTF8.GetBytes(line + "\n");
                await _stream.WriteAsync(bytes).ConfigureAwait(false);
                await _stream.FlushAsync().ConfigureAwait(false);
            }
        }
        catch { /* 连接断开：由读循环统一上报 */ }
    }

    /// <summary>读取下一条 JSON 对象消息；连接关闭返回 null。空行与无法解析的行会被跳过。</summary>
    public async Task<JsonObject?> ReadAsync(CancellationToken ct = default)
    {
        while (true)
        {
            var line = await _reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null) { return null; }
            if (line.Length == 0) { continue; }
            try
            {
                if (JsonNode.Parse(line) is JsonObject obj) { return obj; }
            }
            catch { /* 忽略非法行 */ }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) { return; }
        _outbound.Writer.TryComplete();
        // 先给写出队列一点时间把已入队的消息（如 reject/bye/终局投影）刷出去，再关闭 socket。
        try { await _writeLoop.WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); } catch { }
        try { _client.Close(); } catch { }
        try { _reader.Dispose(); } catch { }
        try { await _stream.DisposeAsync().ConfigureAwait(false); } catch { }
    }
}
