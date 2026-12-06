using System.Text;
using System.Text.RegularExpressions;

namespace VitsTranslator;

/// <summary>
/// Таблица с указателями (talk.dat и т.п.): заголовок count,f2,f3 (u32), затем записи из пар (offset,len) u32
/// относительно блоба строк, лежащего в конце файла (base = len − f3). Адрес правила — «КЛЮЧ#смещение»:
/// смещение пары от пары-ключа строки (первое вхождение ключа в слова файла).
/// Запись: новая строка дописывается в конец блоба, пара перенаправляется, f3 растёт.
/// </summary>
public sealed class PtrTable
{
    static readonly Regex KeyRe = new("^[A-Z][A-Z0-9_]{4,}$", RegexOptions.Compiled);
    readonly byte[] _head;
    readonly byte[] _blob;
    readonly MemoryStream _extra = new();
    readonly Dictionary<string, int> _rows = new(StringComparer.Ordinal);
    readonly uint _f3;

    public static PtrTable Parse(byte[] b)
    {
        return new PtrTable(b);
    }

    PtrTable(byte[] b)
    {
        _f3 = BitConverter.ToUInt32(b, 8);
        int bs = b.Length - (int)_f3;
        _head = b[..bs];
        _blob = b[bs..];
        var keys = new Dictionary<(uint, uint), string>();
        int st = 0;
        for (int i = 0; i <= _blob.Length; i++)
        {
            if (i == _blob.Length || _blob[i] == 0)
            {
                int ln = i - st;
                if (ln >= 5 && ln < 128)
                {
                    string s = Encoding.UTF8.GetString(_blob, st, ln);
                    if (KeyRe.IsMatch(s)) keys.TryAdd(((uint)st, (uint)ln), s);
                }
                st = i + 1;
            }
        }
        for (int p = 12; p + 8 <= _head.Length; p += 4)
        {
            var pr = (BitConverter.ToUInt32(_head, p), BitConverter.ToUInt32(_head, p + 4));
            if (keys.TryGetValue(pr, out var k)) { _rows.TryAdd(k, p); keys.Remove(pr); }
        }
    }

    public int RowCount => _rows.Count;

    public bool TryResolve(string addr, out int pos)
    {
        pos = 0;
        int h = addr.LastIndexOf('#');
        if (h < 0 || !int.TryParse(addr.AsSpan(h + 1), out int rel)) return false;
        if (!_rows.TryGetValue(addr[..h], out int p)) return false;
        pos = p + rel;
        return pos >= 12 && pos + 8 <= _head.Length;
    }

    public string Get(int pos)
    {
        uint o = BitConverter.ToUInt32(_head, pos), l = BitConverter.ToUInt32(_head, pos + 4);
        if ((long)o + l > _blob.Length + _extra.Length) return "\u0001bad";
        if (o < _blob.Length) return Encoding.UTF8.GetString(_blob, (int)o, (int)l);
        return Encoding.UTF8.GetString(_extra.GetBuffer(), (int)(o - _blob.Length), (int)l);
    }

    public void Set(int pos, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        uint off = (uint)(_blob.Length + _extra.Length);
        _extra.Write(bytes);
        _extra.WriteByte(0);
        BitConverter.TryWriteBytes(_head.AsSpan(pos), off);
        BitConverter.TryWriteBytes(_head.AsSpan(pos + 4), (uint)bytes.Length);
    }

    public byte[] Serialize()
    {
        var res = new byte[_head.Length + _blob.Length + _extra.Length];
        _head.CopyTo(res, 0);
        _blob.CopyTo(res, _head.Length);
        _extra.GetBuffer().AsSpan(0, (int)_extra.Length).CopyTo(res.AsSpan(_head.Length + _blob.Length));
        BitConverter.TryWriteBytes(res.AsSpan(8), _f3 + (uint)_extra.Length);
        return res;
    }
}
