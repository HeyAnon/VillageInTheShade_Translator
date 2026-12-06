using System.Buffers.Binary;
using System.Text;

namespace VitsTranslator;

/// <summary>
/// Одна запись архива FAFULLFS.
/// Поля восстановлены по data/misc_1_00.dat:
/// Hash — 64-битный идентификатор (алгоритм не известен, поэтому новые записи создать нельзя),
/// NameOffset — смещение имени в таблице имён,
/// Size / Offset — размер и позиция данных в файле,
/// Timestamp — время записи (сохраняется как есть).
/// </summary>
public sealed record FafEntry(string Name, ulong Hash, ulong NameOffset, ulong Reserved, long Offset, long Size, ulong Timestamp);

/// <summary>
/// Чтение и пересборка контейнера FAFULLFS.
/// Заголовок 48 байт: магия[8], count u32, version u32, nameOff u64, nameSize u64, recordsOff u64, reserved u64.
/// Таблица записей: count * 48 байт, сразу перед таблицей имён в конце файла.
/// </summary>
public sealed class FafArchive
{
    public const int HeaderSize = 48;
    public const int RecordSize = 48;
    public const int DataAlign = 0x200;

    static readonly byte[] Magic = "FAFULLFS"u8.ToArray();

    public string Path { get; }
    public uint Version { get; }
    public ulong HeaderReserved { get; }
    public long RecordsOffset { get; private set; }
    public IReadOnlyList<FafEntry> Entries { get; }

    FafArchive(string path, uint version, ulong headerReserved, List<FafEntry> entries)
    {
        Path = path;
        Version = version;
        HeaderReserved = headerReserved;
        Entries = entries;
    }

    public static FafArchive Open(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        Span<byte> header = stackalloc byte[HeaderSize];
        fs.ReadExactly(header);

        if (!header[..8].SequenceEqual(Magic))
            throw new InvalidDataException($"{path}: не FAFULLFS.");

        uint count = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(header[12..]);
        ulong nameOff = BinaryPrimitives.ReadUInt64LittleEndian(header[16..]);
        ulong nameSize = BinaryPrimitives.ReadUInt64LittleEndian(header[24..]);
        ulong recOff = BinaryPrimitives.ReadUInt64LittleEndian(header[32..]);
        ulong reserved = BinaryPrimitives.ReadUInt64LittleEndian(header[40..]);

        if (nameSize > int.MaxValue || (ulong)count * RecordSize > int.MaxValue)
            throw new InvalidDataException($"{path}: таблица имён или записей слишком большая.");

        byte[] names = new byte[(int)nameSize];
        fs.Seek((long)nameOff, SeekOrigin.Begin);
        fs.ReadExactly(names);

        byte[] records = new byte[(int)count * RecordSize];
        fs.Seek((long)recOff, SeekOrigin.Begin);
        fs.ReadExactly(records);

        var entries = new List<FafEntry>((int)count);
        for (int i = 0; i < count; i++)
        {
            var r = records.AsSpan(i * RecordSize, RecordSize);
            ulong hash = BinaryPrimitives.ReadUInt64LittleEndian(r);
            ulong nameIdx = BinaryPrimitives.ReadUInt64LittleEndian(r[8..]);
            ulong rsv = BinaryPrimitives.ReadUInt64LittleEndian(r[16..]);
            long size = (long)BinaryPrimitives.ReadUInt64LittleEndian(r[24..]);
            long offset = (long)BinaryPrimitives.ReadUInt64LittleEndian(r[32..]);
            ulong time = BinaryPrimitives.ReadUInt64LittleEndian(r[40..]);

            entries.Add(new FafEntry(ReadCString(names, nameIdx), hash, nameIdx, rsv, offset, size, time));
        }

        return new FafArchive(path, version, reserved, entries) { RecordsOffset = (long)recOff };
    }

    /// <summary>Открывает поток данных одной записи для чтения.</summary>
    public static Stream OpenEntry(FileStream archive, FafEntry entry)
    {
        archive.Seek(entry.Offset, SeekOrigin.Begin);
        return new SubStream(archive, entry.Size);
    }

    /// <summary>
    /// Пересобирает архив в outPath. Записи из replacements подменяют содержимое
    /// (порядок, хэши, имена и время сохраняются). Остальные копируются побайтно.
    /// </summary>
    public void Repack(string outPath, IReadOnlyDictionary<string, byte[]> replacements)
    {
        string tmp = outPath + ".tmp";
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(outPath))!);

        using var src = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        using (var dst = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20))
        {
            // Заголовок пишем в конце, сейчас резервируем место.
            dst.Write(new byte[HeaderSize]);
            PadTo(dst, DataAlign);

            var newOffsets = new long[Entries.Count];
            var newSizes = new long[Entries.Count];

            for (int i = 0; i < Entries.Count; i++)
            {
                var e = Entries[i];
                PadTo(dst, DataAlign);
                newOffsets[i] = dst.Position;

                if (replacements.TryGetValue(e.Name, out byte[]? data))
                {
                    dst.Write(data);
                    newSizes[i] = data.Length;
                }
                else
                {
                    src.Seek(e.Offset, SeekOrigin.Begin);
                    CopyExact(src, dst, e.Size);
                    newSizes[i] = e.Size;
                }
            }

            // Таблица имён: строки с нулём в конце, порядок как у записей.
            var nameTable = new MemoryStream();
            var nameOffsets = new ulong[Entries.Count];
            for (int i = 0; i < Entries.Count; i++)
            {
                nameOffsets[i] = (ulong)nameTable.Position;
                byte[] nb = Encoding.UTF8.GetBytes(Entries[i].Name);
                nameTable.Write(nb);
                nameTable.WriteByte(0);
            }

            PadTo(dst, DataAlign);
            long recOff = dst.Position;
            var rec = new byte[RecordSize];
            for (int i = 0; i < Entries.Count; i++)
            {
                var e = Entries[i];
                BinaryPrimitives.WriteUInt64LittleEndian(rec, e.Hash);
                BinaryPrimitives.WriteUInt64LittleEndian(rec.AsSpan(8), nameOffsets[i]);
                BinaryPrimitives.WriteUInt64LittleEndian(rec.AsSpan(16), e.Reserved);
                BinaryPrimitives.WriteUInt64LittleEndian(rec.AsSpan(24), (ulong)newSizes[i]);
                BinaryPrimitives.WriteUInt64LittleEndian(rec.AsSpan(32), (ulong)newOffsets[i]);
                BinaryPrimitives.WriteUInt64LittleEndian(rec.AsSpan(40), e.Timestamp);
                dst.Write(rec);
            }

            long nameOff = dst.Position;
            nameTable.Position = 0;
            nameTable.CopyTo(dst);

            var header = new byte[HeaderSize];
            Magic.CopyTo(header, 0);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), (uint)Entries.Count);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), Version);
            BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(16), (ulong)nameOff);
            BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(24), (ulong)nameTable.Length);
            BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(32), (ulong)recOff);
            BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(40), HeaderReserved);
            dst.Seek(0, SeekOrigin.Begin);
            dst.Write(header);
        }

        File.Move(tmp, outPath, overwrite: true);
    }

    int IndexOf(string name)
    {
        for (int i = 0; i < Entries.Count; i++) if (Entries[i].Name == name) return i;
        return -1;
    }

    /// <summary>
    /// Дописывает новые данные нескольких записей в конец файла и меняет в таблице только размер и смещение этих записей.
    /// Возвращает исходные записи таблицы и исходную длину файла (для отката).
    /// </summary>
    public (List<(string Name, byte[] Record)> Originals, long OriginalLength) PatchMany(IReadOnlyList<(string Name, byte[] Data)> items)
    {
        using var fs = new FileStream(Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1 << 16);
        long origLen = fs.Length;
        var originals = new List<(string, byte[])>();
        foreach (var (name, data) in items)
        {
            int idx = IndexOf(name);
            if (idx < 0) throw new FileNotFoundException($"Записи нет в архиве: {name}");
            long recPos = RecordsOffset + (long)idx * RecordSize;
            var rec = new byte[RecordSize];
            fs.Seek(recPos, SeekOrigin.Begin);
            fs.ReadExactly(rec);

            long newOff = (fs.Length + DataAlign - 1) / DataAlign * DataAlign;
            fs.SetLength(newOff);
            fs.Seek(newOff, SeekOrigin.Begin);
            fs.Write(data);

            var nrec = (byte[])rec.Clone();
            BinaryPrimitives.WriteUInt64LittleEndian(nrec.AsSpan(24), (ulong)data.Length);
            BinaryPrimitives.WriteUInt64LittleEndian(nrec.AsSpan(32), (ulong)newOff);
            fs.Seek(recPos, SeekOrigin.Begin);
            fs.Write(nrec);
            originals.Add((name, rec));
        }
        return (originals, origLen);
    }

    /// <summary>Откат PatchMany: возвращает исходные записи и обрезает файл.</summary>
    public void RestoreMany(IEnumerable<(string Name, byte[] Record)> originals, long originalLength)
    {
        using var fs = new FileStream(Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None, 1 << 16);
        foreach (var (name, rec) in originals)
        {
            int idx = IndexOf(name);
            if (idx < 0) throw new FileNotFoundException($"Записи нет в архиве: {name}");
            fs.Seek(RecordsOffset + (long)idx * RecordSize, SeekOrigin.Begin);
            fs.Write(rec);
        }
        fs.SetLength(originalLength);
    }

    static string ReadCString(byte[] buf, ulong start)
    {
        if (start >= (ulong)buf.Length)
            throw new InvalidDataException("Смещение имени вне таблицы имён.");
        int i = (int)start;
        while (i < buf.Length && buf[i] != 0) i++;
        return Encoding.UTF8.GetString(buf, (int)start, i - (int)start);
    }

    static void PadTo(Stream s, int align)
    {
        long rem = s.Position % align;
        if (rem != 0) s.Write(new byte[align - rem]);
    }

    static void CopyExact(Stream src, Stream dst, long count)
    {
        var buf = new byte[1 << 20];
        while (count > 0)
        {
            int n = src.Read(buf, 0, (int)Math.Min(buf.Length, count));
            if (n <= 0) throw new EndOfStreamException("Неожиданный конец архива.");
            dst.Write(buf, 0, n);
            count -= n;
        }
    }

    /// <summary>Поток-окно на один участок файла.</summary>
    sealed class SubStream : Stream
    {
        readonly Stream _inner;
        readonly long _total;
        long _left;

        public SubStream(Stream inner, long length)
        {
            _inner = inner;
            _total = length;
            _left = length;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _total;
        public override long Position { get => _total - _left; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_left <= 0) return 0;
            int n = _inner.Read(buffer, offset, (int)Math.Min(count, _left));
            _left -= n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
