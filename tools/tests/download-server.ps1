<#
.SYNOPSIS
    插件下载探针用的本地测试服务器（127.0.0.1:18760）。

.DESCRIPTION
    这是 handoff 第 6 节里那个「自建 18760 测试服务器」的可复用版本。用 TcpListener 手写
    HTTP/1.1，而不是 HttpListener，原因是这些用例必须能被精确控制：

      * 忽略 Range 的 200、总长不符的 206、半路 RST 掉线、只发头部不发正文的 stall，
        HttpListener 都做不到（它会把响应缓冲完再发，也不让你中途断开）；
      * HttpListener 在非管理员账户下需要 urlacl 预留，TcpListener 不需要。

    内容按 token 生成：byte[i] = (i * 31 + Seed(token)) & 0xFF，Seed 是 FNV-1a 32 位哈希
    的最低字节。探针插件用同一套算法在本机算出期望的 SHA-1，所以不需要额外传文件。

    路由（只读路由对方法不敏感，取正文的路由自己校验方法）：
      /ok/<token>/<size>        200 或 206（支持 Range），size 字节
      /404/<token>              404
      /auth/<token>[/<size>]    要求 Authorization: Bearer <token>，否则 403；通过后同 /ok
      /authboth/<token>[/<size>] 同时要求 Authorization: Bearer <token> 与 X-Probe: <token>
      /post/<token>             只接受 POST，回 "post-ok token=… len=… sha1=… auth=…"
      /redirectother/<token>[/<size>] 302 跳到 http://localhost:<port>/auth/<token>/<size>（换主机）
      /wrong/<token>[/<size>]     200，size 字节（默认 1024）且内容与 /ok/<token> 不同（触发 SHA-1 不符）
      /slow/<token>             200，196608 字节，48 KiB/s（约 4 秒）
      /stall/<token>            200，声明 1 MiB，只发 4096 字节后挂住
      /drop/<token>[/<size>]      200，声明 size（默认 512 KiB），只发 65536 字节就 FIN（模拟半路掉线）
      /droponce/<token>/<size>  第一次（无 Range）RST，带 Range 的后续请求正常续传
      /norange/<token>/<size>   永远 200 全量，忽略 Range
      /badrange/<token>/<size>  带 Range 时回 206，但 Content-Range 总长比真实大 1
      /huge/<token>             200，声明 16 GiB，不发正文
      /v12/text/<token>/<size>        200 text/plain，Pattern(size, token)（GET/HEAD）
      /v12/bytes/<token>/<size>       200 application/octet-stream，Pattern(size, token)（下载任务源）
      /v12/echo/<token>               200 text/plain，回显 token/method/X-Probe/请求体
      /v12/status/<code>              按给定状态码返回，body 为 status-<code>
      /v12/redir-same/<token>         302 -> /v12/echo/<token>（同主机相对跳转）
      /v12/redir-other/<token>        302 -> http://localhost:<port>/v12/echo/<token>（跨主机名）
      /v12/loop/<token>               302 -> 自身（无限跳，用于 5 跳上限）
      /v12/bigbody/<size>             200 声明 size 字节，64 KiB 分块发 0x61（大响应体/超限）
      /_stats                   统计 JSON（hits / bytes / 每行日志）
      /_log                     原始日志文本（path|range|status|bytes）
      /_reset                   清零统计
      /_shutdown                停止服务器

.PARAMETER SelfTest
    起服务、跑一组针对路由与边界行为的自检、打印结果并退出。用来验证服务器本身，
    不需要启动器，也不需要探针插件。

.EXAMPLE
    pwsh -File tools\tests\download-server.ps1
    pwsh -File tools\tests\download-server.ps1 -SelfTest
#>
[CmdletBinding()]
param(
    [int]$Port = 18760,
    [string]$LogPath = '',
    [switch]$SelfTest
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$source = @'
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

public static class ProbeServer
{
    const int KiB = 1024;
    static TcpListener _listener;
    static volatile bool _stop;
    static readonly object Gate = new object();
    static readonly Dictionary<string, int> Hits = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, long> Sent = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
    static readonly List<string> Log = new List<string>();
    static readonly object LogGate = new object();
    static string _logPath;
    static string _started;
    [ThreadStatic] static TcpClient _current;
    public static int Port;

    public static void Run(int port, string logPath)
    {
        Port = port;
        _logPath = logPath;
        _started = DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);
        _stop = false;
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start(64);
        try
        {
            while (!_stop)
            {
                TcpClient client;
                try { client = _listener.AcceptTcpClient(); }
                catch (SocketException) { if (_stop) break; throw; }
                catch (InvalidOperationException) { break; }
                ThreadPool.QueueUserWorkItem(delegate(object state) { Handle((TcpClient)state); }, client);
            }
        }
        finally
        {
            try { _listener.Stop(); } catch { }
            _listener = null;
        }
    }

    public static void Stop()
    {
        _stop = true;
        try { if (_listener != null) _listener.Stop(); } catch { }
    }

    // ---------- 内容生成：与 VB 探针共用同一套公式 ----------
    public static int SeedOf(string token)
    {
        uint hash = 2166136261u;
        foreach (char c in (token ?? ""))
        {
            hash ^= (byte)(c & 0xFF);
            hash *= 16777619u;
        }
        return (int)(hash & 0xFF);
    }

    public static byte[] Pattern(long size, string token)
    {
        if (size < 0) size = 0;
        byte[] buf = new byte[size];
        int seed = SeedOf(token);
        for (long i = 0; i < size; i++) buf[i] = (byte)((i * 31 + seed) & 0xFF);
        return buf;
    }

    // ---------- 连接处理 ----------
    static void Handle(TcpClient client)
    {
        string path = ""; string rangeHeader = ""; int status = 0; long written = 0;
        string method = "GET";
        Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        byte[] body = new byte[0];
        bool abort = false;
        try
        {
            using (client)
            {
                _current = client;
                client.NoDelay = true;
                client.ReceiveTimeout = 5000;
                client.SendTimeout = 120000;
                NetworkStream stream = client.GetStream();
                string head = ReadHead(stream);
                if (head == null) return;
                string[] lines = head.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                string[] requestLine = lines[0].Split(' ');
                if (requestLine.Length < 2) return;
                method = requestLine[0].ToUpperInvariant();
                path = requestLine[1];
                int query = path.IndexOf('?');
                if (query >= 0) path = path.Substring(0, query);
                for (int i = 1; i < lines.Length; i++)
                {
                    int colon = lines[i].IndexOf(':');
                    if (colon <= 0) continue;
                    string name = lines[i].Substring(0, colon).Trim();
                    string value = lines[i].Substring(colon + 1).Trim();
                    headers[name] = value;
                    if (string.Equals(name, "Range", StringComparison.OrdinalIgnoreCase))
                        rangeHeader = value;
                }
                body = ReadBody(stream, headers);
                Count(path);
                status = Serve(stream, method, path, headers, body, rangeHeader, out written, out abort);
            }
        }
        catch (Exception ex)
        {
            status = status == 0 ? -1 : status;
            Note(path, rangeHeader, status, written, "m=" + method + " EX " + ex.GetType().Name);
            return;
        }
        Note(path, rangeHeader, status, written, "m=" + method + (abort ? " abort" : ""));
    }

    static byte[] ReadBody(NetworkStream stream, Dictionary<string, string> headers)
    {
        string lengthText;
        if (!headers.TryGetValue("Content-Length", out lengthText)) return new byte[0];
        int length;
        if (!int.TryParse(lengthText, NumberStyles.Integer, CultureInfo.InvariantCulture, out length) || length <= 0)
            return new byte[0];
        if (length > 1024 * 1024) length = 1024 * 1024;
        byte[] buffer = new byte[length];
        int offset = 0;
        while (offset < length)
        {
            int n = stream.Read(buffer, offset, length - offset);
            if (n <= 0) break;
            offset += n;
        }
        if (offset == length) return buffer;
        byte[] partial = new byte[offset];
        Buffer.BlockCopy(buffer, 0, partial, 0, offset);
        return partial;
    }

    static string HeaderOf(Dictionary<string, string> headers, string name)
    {
        string value;
        return headers.TryGetValue(name, out value) ? value : null;
    }

    static string Sha1Hex(byte[] data)
    {
        using (SHA1 sha = SHA1.Create())
        {
            byte[] hash = sha.ComputeHash(data == null ? new byte[0] : data);
            StringBuilder sb = new StringBuilder(hash.Length * 2);
            foreach (byte b in hash) sb.Append(b.ToString("x2", CultureInfo.InvariantCulture));
            return sb.ToString();
        }
    }

    static string ReadHead(NetworkStream stream)
    {
        MemoryStream buffer = new MemoryStream();
        byte[] one = new byte[1];
        int matched = 0;
        while (true)
        {
            int n = stream.Read(one, 0, 1);
            if (n <= 0) return null;
            buffer.WriteByte(one[0]);
            if ((matched == 0 || matched == 2) && one[0] == (byte)'\r') matched++;
            else if ((matched == 1 || matched == 3) && one[0] == (byte)'\n') matched++;
            else if (one[0] == (byte)'\r') matched = 1;
            else matched = 0;
            if (matched == 4) break;
            if (buffer.Length > 64 * 1024) return null;
        }
        return Encoding.ASCII.GetString(buffer.ToArray());
    }

    static string Segment(string path, int index)
    {
        string[] parts = path.Trim('/').Split('/');
        return index < parts.Length ? parts[index] : "";
    }

    static long SegmentLong(string path, int index, long fallback)
    {
        long value;
        if (long.TryParse(Segment(path, index), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value >= 0)
            return value;
        return fallback;
    }

    static long ParseRangeStart(string rangeHeader)
    {
        if (string.IsNullOrEmpty(rangeHeader)) return -1;
        string value = rangeHeader.Trim();
        if (!value.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return -1;
        value = value.Substring(6).Trim();
        int dash = value.IndexOf('-');
        if (dash <= 0) return -1;
        long start;
        if (!long.TryParse(value.Substring(0, dash), NumberStyles.Integer, CultureInfo.InvariantCulture, out start)) return -1;
        return start;
    }

    static int Serve(NetworkStream stream, string method, string path, Dictionary<string, string> headers, byte[] body, string rangeHeader, out long written, out bool abort)
    {
        written = 0; abort = false;
        string kind = Segment(path, 0).ToLowerInvariant();
        string token = Segment(path, 1);
        long rangeStart = ParseRangeStart(rangeHeader);

        switch (kind)
        {
            case "_stats":
                return WriteJson(stream, StatsJson(), out written);
            case "_log":
                return WriteText(stream, LogText(), out written);
            case "_reset":
                lock (Gate) { Hits.Clear(); Sent.Clear(); Log.Clear(); }
                return WriteText(stream, "reset", out written);
            case "_shutdown":
                WriteText(stream, "bye", out written);
                Stop();
                return 200;
            case "404":
                return WriteText(stream, "not found", out written, 404);
            case "auth":
            {
                long size = SegmentLong(path, 2, 4096);
                if (!string.Equals(HeaderOf(headers, "Authorization"), "Bearer " + token, StringComparison.Ordinal))
                    return WriteText(stream, "auth-required", out written, 403);
                if (rangeStart >= 0)
                    return WriteBytes(stream, Pattern(size, token), true, rangeStart, out written, 206);
                return WriteBytes(stream, Pattern(size, token), false, 0, out written, 200);
            }
            case "authboth":
            {
                long size = SegmentLong(path, 2, 4096);
                if (!string.Equals(HeaderOf(headers, "Authorization"), "Bearer " + token, StringComparison.Ordinal)
                    || !string.Equals(HeaderOf(headers, "X-Probe"), token, StringComparison.Ordinal))
                    return WriteText(stream, "auth-both-required", out written, 403);
                return WriteBytes(stream, Pattern(size, token), false, 0, out written, 200);
            }
            case "post":
            {
                if (!string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
                    return WriteText(stream, "method=" + method, out written, 405);
                string auth = HeaderOf(headers, "Authorization");
                string text = "post-ok token=" + token + " len=" + body.Length.ToString(CultureInfo.InvariantCulture)
                    + " sha1=" + Sha1Hex(body) + " auth=" + (auth == null ? "-" : auth);
                return WriteText(stream, text, out written);
            }
            case "redirectother":
            {
                long size = SegmentLong(path, 2, 4096);
                StringBuilder redirect = new StringBuilder();
                redirect.Append("HTTP/1.1 302 Found\r\n");
                redirect.Append("Location: http://localhost:").Append(Port.ToString(CultureInfo.InvariantCulture))
                        .Append("/auth/").Append(token).Append("/").Append(size.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                redirect.Append("Content-Length: 0\r\nConnection: close\r\n\r\n");
                byte[] headBytes = Encoding.ASCII.GetBytes(redirect.ToString());
                stream.Write(headBytes, 0, headBytes.Length);
                stream.Flush();
                return 302;
            }
            case "wrong":
            {
                long wrongSize = SegmentLong(path, 2, KiB);
                return WriteBytes(stream, Pattern(wrongSize, "wrong:" + token), false, 0, out written, 200);
            }
            case "pack":
            {
                // 3.11：把磁盘上的整合包样本原样发出去，供远程整合包用例使用
                string packPath = Environment.GetEnvironmentVariable("PCL_PROBE_PACK_RP");
                if (string.IsNullOrEmpty(packPath) || !File.Exists(packPath))
                {
                    return WriteText(stream, "pack not configured", out written, 404);
                }
                byte[] packBytes = File.ReadAllBytes(packPath);
                return WriteBytes(stream, packBytes, false, 0, out written, 200);
            }
            case "huge":
                WriteHead(stream, 200, 17179869184L, false, 0, out written);
                while (!_stop) Thread.Sleep(200);
                return 200;
            case "stall":
                WriteHead(stream, 200, 1048576, false, 0, out written);
                WriteChunk(stream, Pattern(4096, "stall:" + token), ref written);
                for (int i = 0; i < 600 && !_stop; i++) Thread.Sleep(200);
                return 200;
            case "drop":
            {
                long dropSize = SegmentLong(path, 2, 524288);
                WriteHead(stream, 200, dropSize, false, 0, out written);
                WriteChunk(stream, Pattern(Math.Min(65536, dropSize), token), ref written);
                abort = true;
                try { return 200; }
                finally { GracefulClose(stream); }
            }
            case "droponce":
            {
                long size = SegmentLong(path, 2, 262144);
                if (rangeStart >= 0)
                    return WriteBytes(stream, Pattern(size, token), true, rangeStart, out written, 206);
                WriteHead(stream, 200, size, false, 0, out written);
                WriteChunk(stream, Pattern(65536, token), ref written);
                abort = true;
                try { return 200; }
                finally { GracefulClose(stream); }
            }
            case "norange":
            {
                long size = SegmentLong(path, 2, 65536);
                return WriteBytes(stream, Pattern(size, token), false, 0, out written, 200);
            }
            case "badrange":
            {
                long size = SegmentLong(path, 2, 65536);
                if (rangeStart >= 0)
                    return WriteBytes(stream, Pattern(size, token), true, rangeStart, out written, 206, size + 1);
                return WriteBytes(stream, Pattern(size, token), false, 0, out written, 200);
            }
            case "slow":
                return WriteSlow(stream, Pattern(196608, token), 4096, 85, out written);
            case "slowish":
            {
                long size = SegmentLong(path, 2, 98304);
                return WriteSlow(stream, Pattern(size, token), 4096, 85, out written);
            }
            case "v12":
                return ServeV12(stream, method, path, headers, body, out written);
            case "ok":
            case "":
            {
                long size = SegmentLong(path, 2, 65536);
                if (rangeStart >= 0)
                    return WriteBytes(stream, Pattern(size, token), true, rangeStart, out written, 206);
                return WriteBytes(stream, Pattern(size, token), false, 0, out written, 200);
            }
            default:
                return WriteText(stream, "unknown route: " + path, out written, 404);
        }
    }

    // ---------- API v12 测试端点（契约 §4.2） ----------

    static string V12Reason(int status)
    {
        switch (status)
        {
            case 200: return " OK";
            case 302: return " Found";
            case 400: return " Bad Request";
            case 404: return " Not Found";
            case 405: return " Method Not Allowed";
            default: return " Status";
        }
    }

    static int V12Text(NetworkStream stream, string text, int status, out long written)
    {
        byte[] data = Encoding.UTF8.GetBytes(text);
        StringBuilder sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(status.ToString(CultureInfo.InvariantCulture)).Append(V12Reason(status)).Append("\r\n");
        sb.Append("Content-Type: text/plain; charset=utf-8\r\n");
        sb.Append("Content-Length: ").Append(data.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        sb.Append("Connection: close\r\n\r\n");
        byte[] head = Encoding.ASCII.GetBytes(sb.ToString());
        stream.Write(head, 0, head.Length);
        stream.Flush();
        written = 0;
        WriteChunk(stream, data, ref written);
        return status;
    }

    static int V12Redirect(NetworkStream stream, string location, out long written)
    {
        StringBuilder sb = new StringBuilder();
        sb.Append("HTTP/1.1 302 Found\r\n");
        sb.Append("Location: ").Append(location).Append("\r\n");
        sb.Append("Content-Length: 0\r\n");
        sb.Append("Connection: close\r\n\r\n");
        byte[] head = Encoding.ASCII.GetBytes(sb.ToString());
        stream.Write(head, 0, head.Length);
        stream.Flush();
        written = 0;
        return 302;
    }

    static int V12Binary(NetworkStream stream, byte[] data, bool headOnly, out long written)
    {
        StringBuilder sb = new StringBuilder();
        sb.Append("HTTP/1.1 200 OK\r\n");
        sb.Append("Content-Type: application/octet-stream\r\n");
        sb.Append("Content-Length: ").Append(data.Length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        sb.Append("Connection: close\r\n\r\n");
        byte[] head = Encoding.ASCII.GetBytes(sb.ToString());
        stream.Write(head, 0, head.Length);
        stream.Flush();
        written = 0;
        if (!headOnly) WriteChunk(stream, data, ref written);
        return 200;
    }

    static int ServeV12(NetworkStream stream, string method, string path, Dictionary<string, string> headers, byte[] body, out long written)
    {
        written = 0;
        string m = (method ?? "GET").ToUpperInvariant();
        string op = Segment(path, 1).ToLowerInvariant();
        string token = Segment(path, 2);
        switch (op)
        {
            case "text":
            {
                if (m != "GET" && m != "HEAD")
                    return V12Text(stream, "method not allowed", 405, out written);
                long size = SegmentLong(path, 3, -1);
                if (token.Length == 0 || size < 0 || size > 4L * 1024 * 1024)
                    return V12Text(stream, "bad request", 400, out written);
                byte[] data = Pattern(size, token);
                StringBuilder sb = new StringBuilder();
                sb.Append("HTTP/1.1 200 OK\r\n");
                sb.Append("Content-Type: text/plain; charset=utf-8\r\n");
                sb.Append("Content-Length: ").Append(size.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                sb.Append("Connection: close\r\n\r\n");
                byte[] head = Encoding.ASCII.GetBytes(sb.ToString());
                stream.Write(head, 0, head.Length);
                stream.Flush();
                if (m != "HEAD") WriteChunk(stream, data, ref written);
                return 200;
            }
            case "bytes":
            {
                if (m != "GET" && m != "HEAD")
                    return V12Text(stream, "method not allowed", 405, out written);
                long size = SegmentLong(path, 3, -1);
                if (token.Length == 0 || size < 0 || size > 64L * 1024 * 1024)
                    return V12Text(stream, "bad request", 400, out written);
                return V12Binary(stream, Pattern(size, token), m == "HEAD", out written);
            }
            case "echo":
            {
                if (m != "GET" && m != "POST")
                    return V12Text(stream, "method not allowed", 405, out written);
                string probeHeader = HeaderOf(headers, "X-Probe");
                string bodyText = body != null ? Encoding.UTF8.GetString(body) : "";
                string text = "token=" + token + ";method=" + m + ";xprobe=" + (probeHeader ?? "") + ";body=" + bodyText;
                return V12Text(stream, text, 200, out written);
            }
            case "status":
            {
                int code = 0;
                if (!int.TryParse(Segment(path, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out code) || code < 400 || code > 599)
                    return V12Text(stream, "bad request", 400, out written);
                return V12Text(stream, "status-" + code.ToString(CultureInfo.InvariantCulture), code, out written);
            }
            case "redir-same":
                return V12Redirect(stream, "/v12/echo/" + token, out written);
            case "redir-other":
                return V12Redirect(stream, "http://localhost:" + Port.ToString(CultureInfo.InvariantCulture) + "/v12/echo/" + token, out written);
            case "loop":
                return V12Redirect(stream, "/v12/loop/" + token, out written);
            case "bigbody":
            {
                long size = SegmentLong(path, 2, -1);
                if (size < 0 || size > 256L * 1024 * 1024)
                    return V12Text(stream, "bad request", 400, out written);
                StringBuilder sb = new StringBuilder();
                sb.Append("HTTP/1.1 200 OK\r\n");
                sb.Append("Content-Type: application/octet-stream\r\n");
                sb.Append("Content-Length: ").Append(size.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
                sb.Append("Connection: close\r\n\r\n");
                byte[] head = Encoding.ASCII.GetBytes(sb.ToString());
                stream.Write(head, 0, head.Length);
                stream.Flush();
                byte[] chunk = new byte[65536];
                for (int i = 0; i < chunk.Length; i++) chunk[i] = 0x61;
                long left = size;
                try
                {
                    while (left > 0 && !_stop)
                    {
                        int count = (int)Math.Min((long)chunk.Length, left);
                        stream.Write(chunk, 0, count);
                        written += count;
                        left -= count;
                    }
                    stream.Flush();
                }
                catch (IOException) { }
                catch (SocketException) { }
                catch (ObjectDisposedException) { }
                return 200;
            }
            default:
                return V12Text(stream, "unknown route: " + path, 404, out written);
        }
    }

    static void GracefulClose(NetworkStream stream)
    {
        //NetworkStream.Socket 在 .NET Framework 里是 protected，Windows PowerShell 5.1 编译不过；
        //用 TcpClient.Client（public）代替，脚本在 pwsh 7 与 5.1 下都能跑。
        try { if (_current != null) _current.Client.Shutdown(SocketShutdown.Send); } catch { }
    }

    static void ResetConnection(NetworkStream stream)
    {
        try
        {
            if (_current == null) return;
            _current.Client.LingerState = new LingerOption(true, 0);
            _current.Client.Close();
        }
        catch { }
    }

    // ---------- 响应写入 ----------
    static string StatusText(int status)
    {
        switch (status)
        {
            case 200: return " OK";
            case 206: return " Partial Content";
            case 302: return " Found";
            case 403: return " Forbidden";
            case 404: return " Not Found";
            case 405: return " Method Not Allowed";
            default: return " OK";
        }
    }

    static void WriteHead(NetworkStream stream, int status, long length, bool range, long rangeStart, out long written)
    {
        StringBuilder sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(status.ToString(CultureInfo.InvariantCulture)).Append(StatusText(status)).Append("\r\n");
        sb.Append("Content-Type: text/plain; charset=utf-8\r\n");
        sb.Append("Accept-Ranges: bytes\r\n");
        sb.Append("Content-Length: ").Append(length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        if (status == 206)
            sb.Append("Content-Range: bytes ").Append(rangeStart.ToString(CultureInfo.InvariantCulture)).Append("-")
              .Append((rangeStart + length - 1).ToString(CultureInfo.InvariantCulture)).Append("/")
              .Append((rangeStart + length).ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        sb.Append("Connection: close\r\n\r\n");
        byte[] head = Encoding.ASCII.GetBytes(sb.ToString());
        stream.Write(head, 0, head.Length);
        stream.Flush();
        written = 0;
    }

    static int WriteBytes(NetworkStream stream, byte[] body, bool range, long rangeStart, out long written, int status, long totalOverride = -1)
    {
        long total = totalOverride >= 0 ? totalOverride : body.Length;
        long start = range && rangeStart > 0 ? Math.Min(rangeStart, body.Length) : 0;
        long length = body.Length - start;

        StringBuilder sb = new StringBuilder();
        sb.Append("HTTP/1.1 ").Append(status.ToString(CultureInfo.InvariantCulture)).Append(StatusText(status)).Append("\r\n");
        sb.Append("Content-Type: text/plain; charset=utf-8\r\n");
        sb.Append("Accept-Ranges: bytes\r\n");
        sb.Append("Content-Length: ").Append(length.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        if (status == 206)
            sb.Append("Content-Range: bytes ").Append(start.ToString(CultureInfo.InvariantCulture)).Append("-")
              .Append((start + length - 1).ToString(CultureInfo.InvariantCulture)).Append("/")
              .Append(total.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        sb.Append("Connection: close\r\n\r\n");
        byte[] head = Encoding.ASCII.GetBytes(sb.ToString());
        stream.Write(head, 0, head.Length);
        stream.Flush();

        written = 0;
        WriteChunk(stream, Slice(body, start), ref written);
        return status;
    }

    static int WriteSlow(NetworkStream stream, byte[] body, int chunkSize, int delayMs, out long written)
    {
        WriteHead(stream, 200, body.Length, false, 0, out written);
        for (int offset = 0; offset < body.Length; offset += chunkSize)
        {
            int count = Math.Min(chunkSize, body.Length - offset);
            byte[] chunk = new byte[count];
            Buffer.BlockCopy(body, offset, chunk, 0, count);
            stream.Write(chunk, 0, count);
            stream.Flush();
            written += count;
            Thread.Sleep(delayMs);
        }
        return 200;
    }

    static int WriteText(NetworkStream stream, string text, out long written, int status = 200)
    {
        byte[] body = Encoding.UTF8.GetBytes(text);
        return WriteBytes(stream, body, false, 0, out written, status);
    }

    static int WriteJson(NetworkStream stream, string text, out long written)
    {
        return WriteText(stream, text, out written);
    }

    static void WriteChunk(NetworkStream stream, byte[] body, ref long written)
    {
        if (body == null || body.Length == 0) return;
        const int Step = 16384;
        for (int offset = 0; offset < body.Length; offset += Step)
        {
            int count = Math.Min(Step, body.Length - offset);
            stream.Write(body, offset, count);
            written += count;
        }
        stream.Flush();
    }

    static byte[] Slice(byte[] body, long start)
    {
        if (start <= 0) return body;
        if (start >= body.Length) return new byte[0];
        int count = (int)(body.Length - start);
        byte[] tail = new byte[count];
        Buffer.BlockCopy(body, (int)start, tail, 0, count);
        return tail;
    }

    // ---------- 统计 ----------
    static void Count(string path)
    {
        string key = NormalizeKey(path);
        lock (Gate)
        {
            int value;
            Hits.TryGetValue(key, out value);
            Hits[key] = value + 1;
        }
    }

    static string NormalizeKey(string path)
    {
        // /ok/t1/65536 与 /ok/t1 视为同一条，便于按 token 统计请求次数
        string[] parts = path.Trim('/').Split('/');
        if (parts.Length >= 2 && parts[1].Length > 0) return "/" + parts[0].ToLowerInvariant() + "/" + parts[1];
        return "/" + (parts.Length > 0 ? parts[0].ToLowerInvariant() : "");
    }

    static void Note(string path, string range, int status, long bytes, string extra)
    {
        // /v12/* 保留完整路径（含 size/code），e2e 交叉核对按路径 + 方法统计请求；其余路由沿用归一化键。
        string key = path.StartsWith("/v12/", StringComparison.OrdinalIgnoreCase) ? path : NormalizeKey(path);
        lock (Gate)
        {
            long value;
            Sent.TryGetValue(key, out value);
            Sent[key] = value + bytes;
        }
        string line = key + "|" + (string.IsNullOrEmpty(range) ? "-" : range) + "|" + status.ToString(CultureInfo.InvariantCulture) + "|" + bytes.ToString(CultureInfo.InvariantCulture) + (string.IsNullOrEmpty(extra) ? "" : "|" + extra);
        lock (LogGate)
        {
            Log.Add(line);
            if (_logPath != null && _logPath.Length > 0)
            {
                try { File.AppendAllText(_logPath, line + Environment.NewLine, new UTF8Encoding(false)); } catch { }
            }
        }
    }

    static string StatsJson()
    {
        StringBuilder sb = new StringBuilder();
        sb.Append("{\"started\":\"").Append(_started).Append("\",\"hits\":{");
        lock (Gate)
        {
            bool first = true;
            foreach (KeyValuePair<string, int> pair in Hits)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append(Escape(pair.Key)).Append(':').Append(pair.Value.ToString(CultureInfo.InvariantCulture));
            }
            sb.Append("},\"bytes\":{");
            first = true;
            foreach (KeyValuePair<string, long> pair in Sent)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append(Escape(pair.Key)).Append(':').Append(pair.Value.ToString(CultureInfo.InvariantCulture));
            }
        }
        sb.Append("}}");
        return sb.ToString();
    }

    static string LogText()
    {
        lock (LogGate) { return string.Join("\n", Log.ToArray()); }
    }

    static string Escape(string value)
    {
        StringBuilder sb = new StringBuilder("\"");
        foreach (char c in value)
        {
            if (c == '"' || c == '\\') sb.Append('\\').Append(c);
            else if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
            else sb.Append(c);
        }
        return sb.Append('"').ToString();
    }
}
'@

if (-not ('ProbeServer' -as [type])) {
    Add-Type -TypeDefinition $source -Language CSharp -ErrorAction Stop
}

function Invoke-ProbeServer {
    param([int]$ListenPort, [string]$ServerLog)

    if (-not $ServerLog) { $ServerLog = [IO.Path]::Combine($env:TEMP, "pcl-download-probe-$ListenPort.log") }
    Remove-Item $ServerLog -ErrorAction SilentlyContinue
    [ProbeServer]::Run($ListenPort, $ServerLog)
}

function Test-ProbeServer {
    param([int]$ListenPort)

    $base = "http://127.0.0.1:$ListenPort"
    $results = New-Object System.Collections.Generic.List[object]
    # Windows PowerShell 5.1 不会自动加载 System.Net.Http（pwsh 7 自带），显式加载一次
    Add-Type -AssemblyName System.Net.Http -ErrorAction SilentlyContinue | Out-Null
    $client = New-Object System.Net.Http.HttpClient
    $client.Timeout = [TimeSpan]::FromSeconds(30)

    function Add-Result {
        param([string]$Name, [bool]$Pass, [string]$Detail)
        $results.Add([pscustomobject]@{ Name = $Name; Pass = $Pass; Detail = $Detail })
    }

    try {
        # 1) 全量 200
        $resp = $client.GetAsync("$base/ok/selftest/4096").GetAwaiter().GetResult()
        $body = $resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
        Add-Result 'ok:200' ($resp.StatusCode -eq 200 -and $body.Length -eq 4096) ("status=$([int]$resp.StatusCode) len=$($body.Length)")

        # 2) Range 206，Content-Range 正确
        $req = New-Object System.Net.Http.HttpRequestMessage ([System.Net.Http.HttpMethod]::Get), "$base/ok/selftest/4096"
        $req.Headers.Range = New-Object System.Net.Http.Headers.RangeHeaderValue (1024, $null)
        $resp = $client.SendAsync($req).GetAwaiter().GetResult()
        $body = $resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
        $contentRange = $resp.Content.Headers.ContentRange.ToString()
        Add-Result 'ok:206-range' ($resp.StatusCode -eq 206 -and $body.Length -eq 3072 -and $contentRange -eq 'bytes 1024-4095/4096') ("status=$([int]$resp.StatusCode) len=$($body.Length) cr=$contentRange")

        # 3) 404 路由
        $resp = $client.GetAsync("$base/404/t1").GetAwaiter().GetResult()
        Add-Result '404' ($resp.StatusCode -eq 404) ("status=$([int]$resp.StatusCode)")

        # 4) 忽略 Range 的 200
        $req = New-Object System.Net.Http.HttpRequestMessage ([System.Net.Http.HttpMethod]::Get), "$base/norange/t1/2048"
        $req.Headers.Range = New-Object System.Net.Http.Headers.RangeHeaderValue (512, $null)
        $resp = $client.SendAsync($req).GetAwaiter().GetResult()
        $body = $resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
        Add-Result 'norange:200-full' ($resp.StatusCode -eq 200 -and $body.Length -eq 2048) ("status=$([int]$resp.StatusCode) len=$($body.Length)")

        # 5) 总长不符的 206
        $req = New-Object System.Net.Http.HttpRequestMessage ([System.Net.Http.HttpMethod]::Get), "$base/badrange/t1/2048"
        $req.Headers.Range = New-Object System.Net.Http.Headers.RangeHeaderValue (0, $null)
        $resp = $client.SendAsync($req).GetAwaiter().GetResult()
        $contentRange = $resp.Content.Headers.ContentRange.ToString()
        Add-Result 'badrange:206-wrong-total' ($resp.StatusCode -eq 206 -and $contentRange -eq 'bytes 0-2047/2049') ("status=$([int]$resp.StatusCode) cr=$contentRange")

        # 6) 半路 RST：读到的字节数少于声明长度
        $partial = 0
        try {
            $resp = $client.GetAsync("$base/drop/t1", [System.Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
            $stream = $resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult()
            $buffer = New-Object byte[] 65536
            while ($true) {
                $n = $stream.Read($buffer, 0, $buffer.Length)
                if ($n -le 0) { break }
                $partial += $n
            }
        }
        catch { }
        Add-Result 'drop:truncated' ($partial -lt 524288) ("read=$partial")

        # 7) stall：先给 4 KB，之后不再发任何字节（用原始 socket 计时，避开引擎差异）
        $stallOk = $false
        $stallDetail = ''
        $tcp = New-Object System.Net.Sockets.TcpClient
        try {
            $tcp.Connect('127.0.0.1', $ListenPort)
            $raw = $tcp.GetStream()
            $request = [Text.Encoding]::ASCII.GetBytes("GET /stall/t1 HTTP/1.1`r`nHost: 127.0.0.1`r`nConnection: close`r`n`r`n")
            $raw.Write($request, 0, $request.Length)
            $raw.ReadTimeout = 1500
            $buffer = New-Object byte[] 65536
            $total = 0
            $watch = [Diagnostics.Stopwatch]::StartNew()
            try {
                while ($true) {
                    $n = $raw.Read($buffer, 0, $buffer.Length)
                    if ($n -le 0) { break }
                    $total += $n
                    if ($watch.ElapsedMilliseconds -gt 3000) { break }
                }
            } catch {
                # 读超时正是预期：头部与 4 KB 之后服务器保持沉默
            }
            $stallOk = ($total -ge 4096) -and ($watch.ElapsedMilliseconds -ge 1200)
            $stallDetail = "read=$total ms=$([int]$watch.ElapsedMilliseconds)"
        } catch {
            $stallDetail = "exception: $($_.Exception.Message)"
        } finally {
            $tcp.Close()
        }
        Add-Result 'stall:timeout' $stallOk $stallDetail

        # 9) 自定义请求头：没头 403、带头 200
        $resp = $client.GetAsync("$base/auth/hdr/2048").GetAwaiter().GetResult()
        Add-Result 'auth:403' ($resp.StatusCode -eq 403) ("status=$([int]$resp.StatusCode)")
        $authRequest = New-Object System.Net.Http.HttpRequestMessage ([System.Net.Http.HttpMethod]::Get), "$base/auth/hdr/2048"
        $authRequest.Headers.TryAddWithoutValidation('Authorization', 'Bearer hdr') | Out-Null
        $resp = $client.SendAsync($authRequest).GetAwaiter().GetResult()
        $body = $resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult()
        Add-Result 'auth:200' ($resp.StatusCode -eq 200 -and $body.Length -eq 2048) ("status=$([int]$resp.StatusCode) len=$($body.Length)")

        # 10) POST 正文与 SHA-1 回显
        $content = New-Object System.Net.Http.StringContent ('abc', [Text.Encoding]::UTF8, 'text/plain')
        $resp = $client.PostAsync("$base/post/p1", $content).GetAwaiter().GetResult()
        $postText = $resp.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        Add-Result 'post:sha1' ($postText -like '*sha1=a9993e364706816aba3e25717850c26c9cd0d89d*') $postText

        # 11) 换主机重定向：跟到 localhost 后没有 Authorization，应 403
        $resp = $client.GetAsync("$base/redirectother/rd/1024").GetAwaiter().GetResult()
        Add-Result 'redirectother:403' ($resp.StatusCode -eq 403) ("status=$([int]$resp.StatusCode)")

        # 12) 统计可读且计数在累加
        $stats = $client.GetStringAsync("$base/_stats").GetAwaiter().GetResult() | ConvertFrom-Json
        $hits = 0
        foreach ($property in $stats.hits.PSObject.Properties) { if ($property.Name -eq '/ok/selftest') { $hits = [int]$property.Value } }
        Add-Result 'stats:hits' ($hits -ge 2) ("/ok/selftest=$hits")
    }
    finally {
        $client.Dispose()
    }

    $failed = @($results | Where-Object { -not $_.Pass })
    foreach ($item in $results) {
        $mark = if ($item.Pass) { 'PASS' } else { 'FAIL' }
        Write-Host ('  [{0}] {1}  {2}' -f $mark, $item.Name, $item.Detail)
    }
    if ($failed.Count -eq 0) {
        Write-Host ('自检通过：{0} 项' -f $results.Count)
        return 0
    }
    Write-Host ('自检失败：{0}/{1} 项' -f $failed.Count, $results.Count)
    return 1
}

if ($SelfTest) {
    # 自检用独立进程跑服务器，避免 Add-Type 的静态状态在 Runspace 之间的差异
    $selfExe = (Get-Process -Id $PID).Path
    if (-not $selfExe) { $selfExe = [IO.Path]::Combine($PSHOME, 'pwsh.exe') }
    $child = Start-Process -FilePath $selfExe -ArgumentList @(
        '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, '-Port', $Port
    ) -PassThru -WindowStyle Hidden
    try {
        $ready = $false
        for ($i = 0; $i -lt 50; $i++) {
            Start-Sleep -Milliseconds 200
            try {
                $probe = New-Object System.Net.Sockets.TcpClient
                $probe.Connect('127.0.0.1', $Port)
                $probe.Close()
                $ready = $true
                break
            }
            catch { }
        }
        if (-not $ready) { throw "测试服务器未能在端口 $Port 上启动" }
        $code = Test-ProbeServer -ListenPort $Port
        try { Invoke-WebRequest -Uri "http://127.0.0.1:$Port/_shutdown" -TimeoutSec 5 -UseBasicParsing | Out-Null } catch { }
    }
    finally {
        if (-not $child.HasExited) {
            try { $child.WaitForExit(3000) | Out-Null } catch { }
            if (-not $child.HasExited) { Stop-Process -Id $child.Id -Force -ErrorAction SilentlyContinue }
        }
    }
    exit $code
}

Invoke-ProbeServer -ListenPort $Port -ServerLog $LogPath
