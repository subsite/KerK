using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace KSPDashboard
{
    /// <summary>One connected WebSocket client. Sends are queued and never block.</summary>
    public class WsClient
    {
        readonly TcpClient tcp;
        readonly Stream stream;
        readonly object writeLock = new object();
        readonly BlockingCollection<string> outbox = new BlockingCollection<string>(200);
        volatile bool closed;

        internal WsClient(TcpClient tcp, Stream stream)
        {
            this.tcp = tcp;
            this.stream = stream;
        }

        public bool Closed { get { return closed; } }

        public void Send(string text)
        {
            if (closed) return;
            try
            {
                // A client that cannot keep up is dropped rather than buffered forever.
                if (!outbox.TryAdd(text)) Close();
            }
            catch (InvalidOperationException) { }
        }

        internal void SenderLoop()
        {
            try
            {
                foreach (string text in outbox.GetConsumingEnumerable())
                    WriteFrame(1, Encoding.UTF8.GetBytes(text));
            }
            catch (Exception) { }
            Close();
        }

        internal void WriteFrame(int opcode, byte[] payload)
        {
            byte[] frame = WebServer.EncodeFrame(opcode, payload);
            lock (writeLock) stream.Write(frame, 0, frame.Length);
        }

        public void Close()
        {
            if (closed) return;
            closed = true;
            try { outbox.CompleteAdding(); } catch (Exception) { }
            try { tcp.Close(); } catch (Exception) { }
        }
    }

    public struct Incoming
    {
        public WsClient Client;
        public string Text;
    }

    /// <summary>
    /// Small HTTP server for the static panel files plus a WebSocket endpoint at /ws.
    /// Runs on its own threads; game code talks to it through Inbox and Broadcast.
    /// </summary>
    public class WebServer
    {
        const string WsGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
        const int MaxHeaderBytes = 16 * 1024;
        const int MaxMessageBytes = 1024 * 1024;

        readonly IPAddress bind;
        readonly int port;
        readonly string webRoot;
        readonly Action<string> log;
        readonly List<WsClient> clients = new List<WsClient>();
        TcpListener listener;
        volatile bool running;

        public readonly ConcurrentQueue<Incoming> Inbox = new ConcurrentQueue<Incoming>();

        /// <summary>Files generated in memory, by request path (e.g. "/body/Kerbin.png").</summary>
        public readonly ConcurrentDictionary<string, byte[]> Extra =
            new ConcurrentDictionary<string, byte[]>();

        public WebServer(IPAddress bind, int port, string webRoot, Action<string> log)
        {
            this.bind = bind;
            this.port = port;
            this.webRoot = Path.GetFullPath(webRoot);
            this.log = log ?? (s => { });
        }

        public int ClientCount
        {
            get { lock (clients) return clients.Count; }
        }

        public void Start()
        {
            listener = new TcpListener(bind, port);
            listener.Server.SetSocketOption(SocketOptionLevel.Socket,
                SocketOptionName.ReuseAddress, true);
            listener.Start();
            running = true;
            var t = new Thread(AcceptLoop);
            t.IsBackground = true;
            t.Name = "KSPDashboard accept";
            t.Start();
        }

        public void Stop()
        {
            running = false;
            try { listener.Stop(); } catch (Exception) { }
            WsClient[] copy;
            lock (clients) { copy = clients.ToArray(); clients.Clear(); }
            foreach (var c in copy) c.Close();
        }

        public void Broadcast(string text)
        {
            WsClient[] copy;
            lock (clients) copy = clients.ToArray();
            foreach (var c in copy) c.Send(text);
        }

        void AcceptLoop()
        {
            while (running)
            {
                TcpClient tcp;
                try { tcp = listener.AcceptTcpClient(); }
                catch (Exception) { if (!running) return; continue; }
                var t = new Thread(() => Handle(tcp));
                t.IsBackground = true;
                t.Name = "KSPDashboard client";
                t.Start();
            }
        }

        void Handle(TcpClient tcp)
        {
            try
            {
                tcp.NoDelay = true;
                NetworkStream stream = tcp.GetStream();
                stream.ReadTimeout = 10000;
                stream.WriteTimeout = 10000;

                string method, path;
                var headers = ReadRequest(stream, out method, out path);
                if (headers == null) return;

                string upgrade;
                headers.TryGetValue("Upgrade", out upgrade);
                if (upgrade != null && upgrade.IndexOf("websocket",
                        StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    if (path.Split('?')[0] != "/ws")
                    {
                        WriteSimple(stream, "404 Not Found", "Not found");
                        return;
                    }
                    RunWebSocket(tcp, stream, headers);
                    return;
                }

                if (method != "GET" && method != "HEAD")
                {
                    WriteSimple(stream, "405 Method Not Allowed", "Method not allowed");
                    return;
                }
                ServeFile(stream, path, method == "HEAD");
            }
            catch (IOException) { }
            catch (SocketException) { }
            catch (Exception e)
            {
                log("Connection failed: " + e);
            }
            finally
            {
                try { tcp.Close(); } catch (Exception) { }
            }
        }

        static Dictionary<string, string> ReadRequest(Stream stream, out string method,
            out string path)
        {
            method = null;
            path = null;
            var buf = new MemoryStream();
            int state = 0; // counts progress through \r\n\r\n
            while (state < 4)
            {
                int b = stream.ReadByte();
                if (b < 0 || buf.Length > MaxHeaderBytes) return null;
                buf.WriteByte((byte)b);
                if ((state % 2 == 0 && b == '\r') || (state % 2 == 1 && b == '\n')) state++;
                else state = b == '\r' ? 1 : 0;
            }
            string[] lines = Encoding.ASCII.GetString(buf.ToArray())
                .Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            if (lines.Length == 0) return null;
            string[] request = lines[0].Split(' ');
            if (request.Length < 2) return null;
            method = request[0];
            path = request[1];
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0)
                    headers[lines[i].Substring(0, colon).Trim()] =
                        lines[i].Substring(colon + 1).Trim();
            }
            return headers;
        }

        // ---------------------------------------------------------------- static files

        static readonly Dictionary<string, string> Mime =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                { ".html", "text/html; charset=utf-8" },
                { ".js", "text/javascript; charset=utf-8" },
                { ".css", "text/css; charset=utf-8" },
                { ".json", "application/json; charset=utf-8" },
                { ".svg", "image/svg+xml" },
                { ".png", "image/png" },
                { ".jpg", "image/jpeg" },
                { ".ico", "image/x-icon" },
                { ".woff2", "font/woff2" },
            };

        void ServeFile(Stream stream, string rawPath, bool headOnly)
        {
            string rel = Uri.UnescapeDataString(rawPath.Split('?')[0]);
            if (rel.EndsWith("/")) rel += "index.html";
            byte[] generated;
            if (Extra.TryGetValue(rel, out generated))
            {
                string type;
                if (!Mime.TryGetValue(Path.GetExtension(rel), out type))
                    type = "application/octet-stream";
                WriteResponse(stream, "200 OK", type, generated, headOnly);
                return;
            }
            string full = Path.GetFullPath(Path.Combine(webRoot, rel.TrimStart('/')));
            if (!full.StartsWith(webRoot + Path.DirectorySeparatorChar,
                    StringComparison.Ordinal) || !File.Exists(full))
            {
                WriteSimple(stream, "404 Not Found", "Not found");
                return;
            }
            byte[] body = File.ReadAllBytes(full);
            string mime;
            if (!Mime.TryGetValue(Path.GetExtension(full), out mime))
                mime = "application/octet-stream";
            WriteResponse(stream, "200 OK", mime, body, headOnly);
        }

        static void WriteSimple(Stream stream, string status, string text)
        {
            WriteResponse(stream, status, "text/plain; charset=utf-8",
                Encoding.UTF8.GetBytes(text), false);
        }

        static void WriteResponse(Stream stream, string status, string mime, byte[] body,
            bool headOnly)
        {
            string head = "HTTP/1.1 " + status + "\r\n" +
                          "Content-Type: " + mime + "\r\n" +
                          "Content-Length: " + body.Length + "\r\n" +
                          "Cache-Control: no-cache\r\n" +
                          "X-Content-Type-Options: nosniff\r\n" +
                          "Connection: close\r\n\r\n";
            byte[] h = Encoding.ASCII.GetBytes(head);
            stream.Write(h, 0, h.Length);
            if (!headOnly) stream.Write(body, 0, body.Length);
            stream.Flush();
        }

        // ------------------------------------------------------------------ websocket

        void RunWebSocket(TcpClient tcp, NetworkStream stream,
            Dictionary<string, string> headers)
        {
            string key, origin, host;
            headers.TryGetValue("Sec-WebSocket-Key", out key);
            headers.TryGetValue("Origin", out origin);
            headers.TryGetValue("Host", out host);

            // Only pages served by this server may connect, so that some other web
            // site open in the browser cannot send commands to the game.
            Uri originUri;
            if (key == null || origin == null || host == null ||
                !Uri.TryCreate(origin, UriKind.Absolute, out originUri) ||
                !string.Equals(originUri.Authority, host, StringComparison.OrdinalIgnoreCase))
            {
                WriteSimple(stream, "403 Forbidden", "Forbidden");
                return;
            }

            string accept;
            using (var sha = SHA1.Create())
                accept = Convert.ToBase64String(
                    sha.ComputeHash(Encoding.ASCII.GetBytes(key + WsGuid)));
            byte[] resp = Encoding.ASCII.GetBytes(
                "HTTP/1.1 101 Switching Protocols\r\n" +
                "Upgrade: websocket\r\n" +
                "Connection: Upgrade\r\n" +
                "Sec-WebSocket-Accept: " + accept + "\r\n\r\n");
            stream.Write(resp, 0, resp.Length);
            stream.ReadTimeout = Timeout.Infinite;

            var client = new WsClient(tcp, stream);
            lock (clients) clients.Add(client);
            var sender = new Thread(client.SenderLoop);
            sender.IsBackground = true;
            sender.Name = "KSPDashboard send";
            sender.Start();
            log("Client connected: " + tcp.Client.RemoteEndPoint);
            try
            {
                ReadLoop(client, stream);
            }
            catch (IOException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            catch (Exception e)
            {
                log("WebSocket failed: " + e);
            }
            finally
            {
                lock (clients) clients.Remove(client);
                client.Close();
                log("Client disconnected");
            }
        }

        void ReadLoop(WsClient client, Stream stream)
        {
            var message = new MemoryStream();
            var head = new byte[8];
            while (!client.Closed)
            {
                ReadExact(stream, head, 2);
                bool fin = (head[0] & 0x80) != 0;
                int opcode = head[0] & 0x0F;
                bool masked = (head[1] & 0x80) != 0;
                long len = head[1] & 0x7F;
                if (len == 126)
                {
                    ReadExact(stream, head, 2);
                    len = (head[0] << 8) | head[1];
                }
                else if (len == 127)
                {
                    ReadExact(stream, head, 8);
                    len = 0;
                    for (int i = 0; i < 8; i++) len = (len << 8) | head[i];
                }
                if (!masked || len < 0 || len + message.Length > MaxMessageBytes) return;

                var mask = new byte[4];
                ReadExact(stream, mask, 4);
                var payload = new byte[len];
                ReadExact(stream, payload, (int)len);
                for (int i = 0; i < payload.Length; i++) payload[i] ^= mask[i & 3];

                switch (opcode)
                {
                    case 0x8: // close
                        try { client.WriteFrame(0x8, new byte[0]); } catch (Exception) { }
                        return;
                    case 0x9: // ping
                        client.WriteFrame(0xA, payload);
                        break;
                    case 0xA: // pong
                        break;
                    case 0x0:
                    case 0x1:
                        message.Write(payload, 0, payload.Length);
                        if (fin)
                        {
                            Inbox.Enqueue(new Incoming
                            {
                                Client = client,
                                Text = Encoding.UTF8.GetString(message.ToArray())
                            });
                            message.SetLength(0);
                        }
                        break;
                    default:
                        return;
                }
            }
        }

        static void ReadExact(Stream stream, byte[] buf, int count)
        {
            int off = 0;
            while (off < count)
            {
                int n = stream.Read(buf, off, count - off);
                if (n <= 0) throw new EndOfStreamException();
                off += n;
            }
        }

        internal static byte[] EncodeFrame(int opcode, byte[] payload)
        {
            int n = payload.Length;
            int headLen = n < 126 ? 2 : n <= 0xFFFF ? 4 : 10;
            var frame = new byte[headLen + n];
            frame[0] = (byte)(0x80 | opcode);
            if (n < 126)
            {
                frame[1] = (byte)n;
            }
            else if (n <= 0xFFFF)
            {
                frame[1] = 126;
                frame[2] = (byte)(n >> 8);
                frame[3] = (byte)n;
            }
            else
            {
                frame[1] = 127;
                for (int i = 0; i < 8; i++)
                    frame[2 + i] = (byte)((long)n >> (8 * (7 - i)));
            }
            Buffer.BlockCopy(payload, 0, frame, headLen, n);
            return frame;
        }
    }
}
