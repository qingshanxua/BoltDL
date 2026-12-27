// BoltDL · chunked 传输解码
//
// 当服务端拒绝 Range（Transfer-Encoding: chunked）时无法分段，必须顺序流式
// 解出实体字节。原版对应 CContentTypeChecker / CFirstParser 的响应处理路径。

namespace BoltDL.Http;

public sealed class ChunkedDecoder
{
    private enum St { Size, Data, DataCrLf, Trailers, Finished }

    private St _state = St.Size;
    private readonly System.Text.StringBuilder _line = new();
    private long _remainingInChunk;

    public bool Finished => _state == St.Finished;

    /// <summary>喂入原始字节，产出实体字节。返回本次解码出的数据长度。</summary>
    public int Decode(ReadOnlySpan<byte> input, Span<byte> output)
    {
        int wi = 0;
        for (int i = 0; i < input.Length; i++)
        {
            byte b = input[i];

            switch (_state)
            {
                case St.Size:
                    if (b == (byte)'\n')
                    {
                        var text = _line.ToString().Trim();
                        _line.Clear();
                        var semi = text.IndexOf(';');           // chunk 扩展，忽略
                        if (semi >= 0) text = text[..semi];
                        if (!long.TryParse(text, System.Globalization.NumberStyles.HexNumber,
                                           null, out var size))
                            throw new FormatException($"非法 chunk 长度: '{text}'");
                        if (size == 0) { _state = St.Trailers; break; }
                        _remainingInChunk = size;
                        _state = St.Data;
                    }
                    else if (b != (byte)'\r') _line.Append((char)b);
                    break;

                case St.Data:
                    output[wi++] = b;
                    if (--_remainingInChunk == 0) _state = St.DataCrLf;
                    break;

                case St.DataCrLf:
                    if (b == (byte)'\n') _state = St.Size;
                    break;

                case St.Trailers:
                    if (b == (byte)'\n')
                    {
                        if (_line.Length == 0) { _state = St.Finished; }
                        _line.Clear();
                    }
                    else if (b != (byte)'\r') _line.Append((char)b);
                    break;

                case St.Finished:
                    break;
            }
        }
        return wi;
    }
}
