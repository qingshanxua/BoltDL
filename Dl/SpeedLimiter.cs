// BoltDL · 限速
//
// 对照证据：RTTI 中的 CSpeedLimiter / CSpeedLimiterDlg / CDownloadLimits /
// CLimitMonitor / CAddMaxConnDlg / CMaxConnNumbers。
//
// 设计约束（踩过的坑，务必保持）：
//   1) 绝不能在 sink 里 Thread.Sleep —— 反应堆是单线程，睡眠会让一个连接
//      独占到段结束，其余连接饿死（实测表现为只有最后一段有进展）。
//   2) 因此限速表达为「全局令牌桶记账 + 该连接冷却若干毫秒」，
//      由反应堆在该连接冷却期内跳过它的可读集，别的连接照常推进。
//   3) 配合 Connection 每轮的字节预算（限速 64 KB / 不限速 256 KB）以及较小的 SO_RCVBUF，
//      避免内核缓冲把节流后的突发一次性吐出来。

namespace BoltDL.Dl;

public sealed class SpeedLimiter
{
    private long _rateBytesPerSec;
    private double _tokens;
    private double _capacity;
    private long _lastTicks;
    private readonly object _gate = new();      // HTTPS 路径是多线程 worker，必须串行记账

    public SpeedLimiter(long rateBytesPerSec)
    {
        SetRate(rateBytesPerSec);
    }

    /// <summary>上级限速器（界面的全局限速）。两者同时生效，取更严格的冷却时间。</summary>
    public SpeedLimiter? Parent { get; set; }

    public bool Unlimited => Interlocked.Read(ref _rateBytesPerSec) <= 0;
    public long RateBytesPerSec => Interlocked.Read(ref _rateBytesPerSec);

    /// <summary>运行中调整速率（界面「速度限制」页即时生效）。0 = 不限。</summary>
    public void SetRate(long rateBytesPerSec)
    {
        lock (_gate)
        {
            long r = Math.Max(0, rateBytesPerSec);
            Interlocked.Exchange(ref _rateBytesPerSec, r);
            // 桶容量取 0.1 秒的额度：够平滑，又不至于让突发过大
            _capacity = r > 0 ? Math.Max(r * 0.1, 32 * 1024) : 0;
            _tokens = _capacity;
            _lastTicks = Environment.TickCount64;
        }
    }

    public void ResetClock()
    {
        lock (_gate)
        {
            _lastTicks = Environment.TickCount64;
            _tokens = _capacity;
        }
    }

    /// <summary>
    /// 记账 n 字节，返回调用方应冷却的毫秒数（0 = 无需冷却）。
    /// 调用方必须已经把数据落盘再看返回值。
    /// </summary>
    public int Charge(int n)
    {
        int parent = Parent?.Charge(n) ?? 0;
        if (Unlimited) return parent;

        lock (_gate)
        {
            long rate = _rateBytesPerSec;
            long now = Environment.TickCount64;
            double dt = (now - _lastTicks) / 1000.0;
            if (dt > 0)
            {
                _lastTicks = now;
                _tokens = Math.Min(_capacity, _tokens + rate * dt);
            }

            _tokens -= n;
            if (_tokens >= 0) return parent;

            double deficitMs = -_tokens / rate * 1000.0;
            return Math.Max(parent, (int)Math.Min(Math.Ceiling(deficitMs), 500));
        }
    }
}

/// <summary>滑动窗口测速，仅用于进度显示。</summary>
public sealed class RateMeter
{
    private readonly Queue<(long ticks, long total)> _samples = new();
    private const int WindowMs = 1000;

    public double Add(long cumulativeTotal)
    {
        long now = Environment.TickCount64;
        _samples.Enqueue((now, cumulativeTotal));
        while (_samples.Count > 1 && now - _samples.Peek().ticks > WindowMs)
            _samples.Dequeue();

        if (_samples.Count < 2) return 0;
        var (t0, b0) = _samples.Peek();
        var (t1, b1) = _samples.Last();
        double dt = (t1 - t0) / 1000.0;
        return dt <= 0 ? 0 : (b1 - b0) / dt;
    }
}
