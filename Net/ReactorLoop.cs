// BoltDL · select 调度循环
//
// 与原版一致：单个线程用 select 同时等待所有连接的可读/可写状态，
// 不做每连接一线程。对应 WS2_32 的 select + __WSAFDIsSet。

using System.Net.Sockets;

namespace BoltDL.Net;

public sealed class Reactor
{
    private readonly List<Connection> _conns = new();
    private readonly List<Socket> _read = new();
    private readonly List<Socket> _write = new();
    private readonly List<Socket> _error = new();

    public int ActiveCount => _conns.Count;

    public void Add(Connection c) => _conns.Add(c);

    /// <summary>
    /// 驱动直到 <paramref name="keepGoing"/> 返回 false（或全部连接结束）。
    /// <paramref name="onIdle"/> 在每轮 select 超时后调用，用于推进定时任务（限速、重试）。
    /// </summary>
    public void Run(Func<bool> keepGoing, Action? onIdle = null, int idleMicros = 20_000)
    {
        while (keepGoing())
        {
            _read.Clear();
            _write.Clear();
            _error.Clear();

            for (int i = _conns.Count - 1; i >= 0; i--)
            {
                var c = _conns[i];
                if (c.State is ConnState.Done or ConnState.Failed)
                {
                    _conns.RemoveAt(i);
                    continue;
                }
                var s = c.Socket;
                if (s is null) continue;

                switch (c.State)
                {
                    case ConnState.Connecting:
                    case ConnState.Sending:
                        _write.Add(s);
                        _error.Add(s);
                        break;
                    case ConnState.RecvHeader:
                    case ConnState.RecvBody:
                        if (c.WantsRead) _read.Add(s);
                        _error.Add(s);
                        break;
                }
            }

            if (_read.Count == 0 && _write.Count == 0 && _error.Count == 0)
            {
                onIdle?.Invoke();
                // 全部连接处于限速冷却或等待定时任务；短睡避免忙等
                Thread.Sleep(2);
                continue;
            }

            List<Socket>? r = _read.Count > 0 ? _read : null;
            List<Socket>? w = _write.Count > 0 ? _write : null;
            List<Socket>? e = _error.Count > 0 ? _error : null;

            try
            {
                Socket.Select(r, w, e, idleMicros);
            }
            catch (SocketException)
            {
                onIdle?.Invoke();
                continue;
            }

            // 错误集：connect 失败在 Windows 上只出现在这里
            if (e is not null)
                foreach (var sock in e)
                    Find(sock)?.OnError();

            if (w is not null)
                foreach (var sock in w)
                    Find(sock)?.OnWritable();

            if (r is not null)
                foreach (var sock in r)
                    Find(sock)?.OnReadable();

            // 空闲超时：卡住的连接判失败，交给上层重试
            long now = Environment.TickCount64;
            for (int i = 0; i < _conns.Count; i++) _conns[i].CheckTimeout(now);

            onIdle?.Invoke();
        }
    }

    private Connection? Find(Socket s)
    {
        for (int i = 0; i < _conns.Count; i++)
            if (ReferenceEquals(_conns[i].Socket, s)) return _conns[i];
        return null;
    }

    public void Shutdown()
    {
        foreach (var c in _conns) c.Cancel();
        _conns.Clear();
    }
}
