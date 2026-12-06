using System.Buffers.Binary;
using System.Text;

namespace VitsTranslator;

/// <summary>
/// data/database/string.dat.
/// Заголовок 12 байт: count u32, recordsBytes u32 (count*88), blobBytes u32.
/// Запись 92 байта: size u32 (=88), id u32, flag u32, 8 x (offset u32, length u32), 4 x u32 нулей.
/// Слоты строк: 0 ключ, 1 JA, 2 EN, 3 FR, 4 ES, 5 zh-TW, 6 KO, 7 zh-CN.
/// Смещения — от начала блоба (12 + count*92), строки UTF-8 с нулём в конце, идут подряд.
/// </summary>
public sealed class StringTable
{
    public const int SlotCount = 8;
    public static readonly string[] SlotNames = ["key", "ja", "en", "fr", "es", "zh-tw", "ko", "zh-cn"];

    public sealed class Row
    {
        public uint Id;
        public uint Flag;
        public uint[] Tail = new uint[4];
        public string[] Slots = new string[SlotCount];
    }

    public List<Row> Rows { get; } = [];

    public static int SlotIndex(string name)
    {
        int i = Array.FindIndex(SlotNames, n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (i < 1) throw new ArgumentException($"Неизвестный слот языка: {name} (допустимо: {string.Join(", ", SlotNames.Skip(1))})");
        return i;
    }

    public static StringTable Parse(byte[] d)
    {
        uint count = BinaryPrimitives.ReadUInt32LittleEndian(d);
        int blobBase = 12 + (int)count * 92;
        var t = new StringTable();
        for (int i = 0; i < count; i++)
        {
            int p = 12 + i * 92;
            if (BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(p)) != 88)
                throw new InvalidDataException($"string.dat: неожиданный размер записи #{i}.");
            var row = new Row
            {
                Id = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(p + 4)),
                Flag = BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(p + 8)),
                Tail = [.. Enumerable.Range(0, 4).Select(j => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(p + 76 + j * 4)))],
            };
            for (int k = 0; k < SlotCount; k++)
            {
                int off = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(p + 12 + k * 8));
                int len = (int)BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(p + 16 + k * 8));
                row.Slots[k] = Encoding.UTF8.GetString(d, blobBase + off, len);
            }
            t.Rows.Add(row);
        }
        return t;
    }

    public byte[] Serialize()
    {
        var blob = new MemoryStream();
        var offs = new (int off, int len)[Rows.Count, SlotCount];
        for (int i = 0; i < Rows.Count; i++)
            for (int k = 0; k < SlotCount; k++)
            {
                byte[] b = Encoding.UTF8.GetBytes(Rows[i].Slots[k]);
                offs[i, k] = ((int)blob.Position, b.Length);
                blob.Write(b);
                blob.WriteByte(0);
            }

        var o = new MemoryStream();
        var w = new byte[4];
        void U(uint v) { BinaryPrimitives.WriteUInt32LittleEndian(w, v); o.Write(w); }

        U((uint)Rows.Count);
        U((uint)Rows.Count * 88);
        U((uint)blob.Length);
        for (int i = 0; i < Rows.Count; i++)
        {
            U(88); U(Rows[i].Id); U(Rows[i].Flag);
            for (int k = 0; k < SlotCount; k++) { U((uint)offs[i, k].off); U((uint)offs[i, k].len); }
            foreach (var tv in Rows[i].Tail) U(tv);
        }
        blob.Position = 0;
        blob.CopyTo(o);
        return o.ToArray();
    }
}
