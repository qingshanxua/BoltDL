// BoltDL · 分段表
//
// 对照证据：BoltDL.exe RTTI 与断言符号
//   ChunksList::{InitFirst, CreateNewItem, Erase, FindMaxFreeChunk, AppendFile,
//                JoinFile, InsertFromReg, EraseRegSubKey, NeedNewConnection,
//                FindChunkWithZipCentralDir, CheckAlternative, ApplyAlternative,
//                AddAlternative}
//   ChunksListItem::JoinWithNext, set_fileName ；CFilePart ；CFragmentsList
//
// 本实现保留其本质：一条文件按字节区间切成若干 chunk，chunk 独立调度、
// 独立记账、可续传；JoinFile 的语义在这里由「单文件随机写」天然满足，
// 不复刻临时分片文件（见 04-clone-design.md 的差异清单 D1）。

using System.Text.Json;
using System.Text.Json.Serialization;

namespace BoltDL.Dl;

public enum ChunkState
{
    Pending,
    Active,
    Done,
    Failed,
}

public sealed class Chunk
{
    public int Index { get; set; }
    /// <summary>闭区间起始偏移。</summary>
    public long Start { get; set; }
    /// <summary>闭区间结束偏移（含）。</summary>
    public long End { get; set; }
    /// <summary>已落盘字节数（从 Start 起连续）。</summary>
    public long Received { get; set; }
    public ChunkState State { get; set; } = ChunkState.Pending;
    public int Attempts { get; set; }

    [JsonIgnore] public long Length => End - Start + 1;
    [JsonIgnore] public long Remaining => Length - Received;
    [JsonIgnore] public long NextOffset => Start + Received;
    [JsonIgnore] public bool IsComplete => Received >= Length;

    public Chunk Clone() => (Chunk)MemberwiseClone();
}

/// <summary>切分策略：固定段数（固定分段切分策略）。</summary>
public static class ChunkPlanner
{
    /// <summary>
    /// 把 [0, total) 切成 <paramref name="connections"/> 段。
    /// 小于 <paramref name="minChunkSize"/> 的尾段并入前一段，避免碎片化小连接
    /// （对应原版 CAddMinSizeForDownlPanelDlg / CMaxConnNumbers 的边界处理思路）。
    /// </summary>
    public static List<Chunk> Plan(long total, int connections, long minChunkSize = 64 * 1024)
    {
        if (total <= 0) throw new ArgumentOutOfRangeException(nameof(total));
        connections = Math.Max(1, connections);

        // 单段不应小于 minChunkSize，否则减少连接数
        long maxUseful = Math.Max(1, total / Math.Max(1, minChunkSize));
        int n = (int)Math.Min(connections, maxUseful);
        n = Math.Max(1, n);

        var list = new List<Chunk>(n);
        long baseSize = total / n;
        long rem = total % n;

        long cursor = 0;
        for (int i = 0; i < n; i++)
        {
            long size = baseSize + (i < rem ? 1 : 0);
            if (size <= 0) continue;
            list.Add(new Chunk
            {
                Index = i,
                Start = cursor,
                End = cursor + size - 1,
            });
            cursor += size;
        }
        return list;
    }
}

/// <summary>续传状态持久化（对应原版把进度写入注册表 ChunksList::InsertFromReg/EraseRegSubKey）。</summary>
public sealed class ChunkMapState
{
    public string Url { get; set; } = "";
    public long Total { get; set; }
    public string? ETag { get; set; }
    public string? LastModified { get; set; }
    public List<Chunk> Chunks { get; set; } = new();

    private static readonly JsonSerializerOptions Opt = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static ChunkMapState? TryLoad(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<ChunkMapState>(File.ReadAllText(path), Opt);
        }
        catch { return null; }
    }

    public void Save(string path)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Opt));
        File.Move(tmp, path, overwrite: true);
    }
}
