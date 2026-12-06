using System.Buffers.Binary;
using System.Text;
using System.Text.RegularExpressions;

namespace VitsTranslator;

/// <summary>
/// data/database/gamesetting.dat (экран настроек).
/// Файл: заголовок, записи (по одной на настройку), в конце блоб строк UTF-8 с нулём;
/// размер блоба — u32 по смещению 8. Строки адресуются парами (offset u32, length u32) от начала блоба.
/// Запись начинается с пары-ключа (SETTING_...), дальше идут группы по 7 пар подряд: JA, EN, FR, ES, zh-TW, KO, zh-CN
/// (заголовок, подпись «выкл», описание, подпись «вкл» и т.д.). Идентификатор строки: «КЛЮЧ#номер группы».
/// Изменённые строки дописываются в конец блоба, остальные смещения не меняются.
/// </summary>
public sealed class GameSettingTable
{
    static readonly Regex KeyRe = new(@"^[A-Z][A-Z0-9]*(_[A-Z0-9]+)+$", RegexOptions.Compiled);

    public sealed class Group
    {
        public required string Id;
        public required int[] Pairs; // позиции 7 пар в файле
    }

    readonly byte[] _d;
    readonly int _blobBase;
    readonly MemoryStream _extra = new();
    public List<Group> Groups { get; } = [];
    readonly Dictionary<string, Group> _byId = new(StringComparer.Ordinal);
    readonly Dictionary<int, (uint off, uint len)> _newPairs = [];

    uint U(int i) => BinaryPrimitives.ReadUInt32LittleEndian(_d.AsSpan(i));

    public static GameSettingTable Parse(byte[] d) => new(d);

    GameSettingTable(byte[] d)
    {
        _d = d;
        uint blobSize = U(8);
        _blobBase = d.Length - (int)blobSize;
        var starts = new Dictionary<uint, uint>();
        for (int p = 0; p < blobSize;)
        {
            int q = Array.IndexOf(d, (byte)0, _blobBase + p);
            starts[(uint)p] = (uint)(q - _blobBase - p);
            p = q - _blobBase + 1;
        }
        bool Valid(int i) => i + 8 <= _blobBase && starts.TryGetValue(U(i), out var l) && l == U(i + 4);
        string Str(int i) => Encoding.UTF8.GetString(d, _blobBase + (int)U(i), (int)U(i + 4));

        var keys = new List<int>();
        for (int i = 12; i + 8 <= _blobBase; i += 4)
            if (Valid(i) && U(i + 4) > 3 && KeyRe.IsMatch(Str(i))) keys.Add(i);

        for (int k = 0; k < keys.Count; k++)
        {
            string key = Str(keys[k]);
            int end = k + 1 < keys.Count ? keys[k + 1] : _blobBase;
            int n = 0;
            for (int i = keys[k] + 8; i + 56 <= end;)
            {
                bool ok = true;
                for (int j = 0; j < 7 && ok; j++) ok = Valid(i + j * 8);
                if (!ok) { i += 4; continue; }
                var g = new Group { Id = $"{key}#{n++}", Pairs = [.. Enumerable.Range(0, 7).Select(j => i + j * 8)] };
                Groups.Add(g);
                _byId[g.Id] = g;
                i += 56;
            }
        }
    }

    public bool TryGet(string id, out Group g) => _byId.TryGetValue(id, out g!);

    public string Get(Group g, int slot)
    {
        int p = g.Pairs[slot - 1];
        var (off, len) = _newPairs.TryGetValue(p, out var np) ? np : (U(p), U(p + 4));
        if (_newPairs.ContainsKey(p)) return Encoding.UTF8.GetString(_extra.GetBuffer(), (int)off, (int)len);
        return Encoding.UTF8.GetString(_d, _blobBase + (int)off, (int)len);
    }

    public void Set(Group g, int slot, string text)
    {
        byte[] b = Encoding.UTF8.GetBytes(text);
        uint off = (uint)(_d.Length - _blobBase + _extra.Length);
        _newPairs[g.Pairs[slot - 1]] = ((uint)_extra.Length, (uint)b.Length);
        _extra.Write(b);
        _extra.WriteByte(0);
        _extraOffsets[g.Pairs[slot - 1]] = off;
    }

    readonly Dictionary<int, uint> _extraOffsets = [];

    public byte[] Serialize()
    {
        var o = new byte[_d.Length + _extra.Length];
        _d.CopyTo(o, 0);
        _extra.GetBuffer().AsSpan(0, (int)_extra.Length).CopyTo(o.AsSpan(_d.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(8), U(8) + (uint)_extra.Length);
        foreach (var (p, (_, len)) in _newPairs)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(p), _extraOffsets[p]);
            BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(p + 4), len);
        }
        return o;
    }
}
