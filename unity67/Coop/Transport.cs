using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace DinaoCoop
{
    /// <summary>
    /// Framed message transport to one peer: [int32 length][byte type][payload]. Type 'J' = UTF-8 JSON
    /// (commands, control), 'S' = binary unit snapshot. TCP for local tests; a Steam transport replaces it later.
    /// Receive happens on a background thread; game code drains <see cref="Inbox"/> on the main thread.
    /// </summary>
    internal class Transport
    {
        public const byte Json = (byte)'J';
        public const byte Snap = (byte)'S';
        public const byte MirrorFrame = (byte)'M';

        public readonly ConcurrentQueue<(byte type, byte[] data)> Inbox = new ConcurrentQueue<(byte, byte[])>();
        public virtual bool Connected => _stream != null;
        public long BytesSent, BytesReceived;
        /// <summary>Increases with every new connection (reconnects included).</summary>
        public int Connection;
        private readonly object _sendLock = new object();
        private NetworkStream _stream;
        private TcpClient _client;
        private TcpListener _listener;
        private volatile bool _closed;

        public static Transport Listen(int port)
        {
            var t = new Transport();
            new Thread(() => t.ListenLoop(port)) { IsBackground = true, Name = "coop-listen" }.Start();
            return t;
        }

        public static Transport Connect(string host, int port)
        {
            var t = new Transport();
            new Thread(() => t.ConnectLoop(host, port)) { IsBackground = true, Name = "coop-connect" }.Start();
            return t;
        }

        private void ListenLoop(int port)
        {
            try
            {
                _listener = new TcpListener(IPAddress.Loopback, port);
                _listener.Start();
                Plugin.Write($"host listening on 127.0.0.1:{port}");
                while (!_closed)
                {
                    var c = _listener.AcceptTcpClient();
                    Plugin.Write("guest connected");
                    Serve(c);
                    Plugin.Write("guest disconnected");
                }
            }
            catch (Exception e) { if (!_closed) Plugin.Write($"listen failed: {e.Message}"); }
        }

        private void ConnectLoop(string host, int port)
        {
            while (!_closed)
            {
                try
                {
                    var c = new TcpClient();
                    c.Connect(host, port);
                    Plugin.Write($"connected to host {host}:{port}");
                    Serve(c);
                    Plugin.Write("lost host connection");
                }
                catch (Exception) { }
                Thread.Sleep(1000);
            }
        }

        private void Serve(TcpClient c)
        {
            _client = c;
            Interlocked.Increment(ref Connection);
            c.NoDelay = true;
            c.SendBufferSize = c.ReceiveBufferSize = 1 << 20;
            var s = c.GetStream();
            _stream = s;
            var header = new byte[5];
            try
            {
                while (!_closed)
                {
                    if (!ReadExactly(s, header, 5)) break;
                    int len = BitConverter.ToInt32(header, 0);
                    if (len < 0 || len > 64 << 20) throw new IOException($"bad frame length {len}");
                    var data = new byte[len];
                    if (!ReadExactly(s, data, len)) break;
                    Interlocked.Add(ref BytesReceived, len + 5);
                    Inbox.Enqueue((header[4], data));
                }
            }
            catch (Exception e) { if (!_closed) Plugin.Write($"receive stopped: {e.Message}"); }
            finally
            {
                _stream = null;
                try { c.Close(); } catch { }
            }
        }

        private static bool ReadExactly(Stream s, byte[] buf, int n)
        {
            int got = 0;
            while (got < n)
            {
                int r = s.Read(buf, got, n - got);
                if (r <= 0) return false;
                got += r;
            }
            return true;
        }

        public bool Send(string json) => Send(Json, Encoding.UTF8.GetBytes(json));

        /// <summary>Small, frequent, loss-tolerant messages (partner cursor and preview): Steam sends them unreliable on
        /// their own channel so they never wait behind the unit stream (the host's tag lagged on the guest, #11).</summary>
        public virtual bool SendFast(string json) => Send(json);

        /// <summary>
        /// Queue a frame; a background thread writes it. The game thread never waits for the network
        /// (a blocking write cost the host 17 ms per frame at 8.8 MB/s). <see cref="QueuedBytes"/> lets the
        /// snapshot system lower its budget when the link cannot keep up.
        /// </summary>
        public virtual bool Send(byte type, byte[] payload, int length = -1)
        {
            if (_stream == null) return false;
            if (length < 0) length = payload.Length;
            Traffic.Add(type, payload, length);
            var frame = new byte[length + 5];
            Buffer.BlockCopy(BitConverter.GetBytes(length), 0, frame, 0, 4);
            frame[4] = type;
            Buffer.BlockCopy(payload, 0, frame, 5, length);
            Interlocked.Add(ref _queuedBytes, frame.Length);
            _outbox.Enqueue(frame);
            _outboxSignal.Set();
            EnsureSender();
            return true;
        }

        public virtual long QueuedBytes => Interlocked.Read(ref _queuedBytes);
        /// <summary>Bytes per second the link can carry (estimate). Local TCP: effectively unlimited.</summary>
        public virtual float SendRate => 64 << 20;
        /// <summary>Seconds the queued data needs to leave: what the guest is behind because of our own backlog.</summary>
        public float QueuedSeconds => QueuedBytes / System.Math.Max(1f, SendRate);
        private long _queuedBytes;
        private readonly ConcurrentQueue<byte[]> _outbox = new ConcurrentQueue<byte[]>();
        private readonly AutoResetEvent _outboxSignal = new AutoResetEvent(false);
        private Thread _sender;

        private void EnsureSender()
        {
            if (_sender != null) return;
            lock (_sendLock)
            {
                if (_sender != null) return;
                _sender = new Thread(SendLoop) { IsBackground = true, Name = "coop-send" };
                _sender.Start();
            }
        }

        /// <summary>0.4.6 test fault (TestMode command "rstop sendhold"): the send thread writes nothing until this
        /// Environment.TickCount64 value, like a slow uplink. 0 = off (always, outside tests).</summary>
        internal static long TestHoldUntil;

        private void SendLoop()
        {
            while (!_closed)
            {
                _outboxSignal.WaitOne(100);
                while (TestHoldUntil > 0 && !_closed && Environment.TickCount64 < TestHoldUntil) Thread.Sleep(5);
                while (_outbox.TryDequeue(out var frame))
                {
                    Interlocked.Add(ref _queuedBytes, -frame.Length);
                    var s = _stream;
                    if (s == null) continue; // disconnected: drop
                    try
                    {
                        s.Write(frame, 0, frame.Length);
                        Interlocked.Add(ref BytesSent, frame.Length);
                    }
                    catch (Exception e) { Plugin.Write($"send failed: {e.Message}"); }
                }
            }
        }

        /// <summary>0.4.5 W1: host drops the guest (local TCP: the connection only; the guest stops its own transport
        /// on "kick"). SteamTransport also bars the account until hosting stops.</summary>
        public virtual void Kick()
        {
            try { _client?.Close(); } catch { }
        }

        public virtual void Close()
        {
            _closed = true;
            try { _client?.Close(); } catch { }
            try { _listener?.Stop(); } catch { }
        }
    }
}
