using System.Text;
using System.Text.Json;

namespace VitsTranslator;

/// <summary>
/// Компактный патчер локализации. Правила лежат отдельно от игры и от патчера (Rules\*.tsv),
/// игровые файлы не пересобираются: новый string.dat дописывается в конец data.dat,
/// меняется одна запись в таблице. Откат — команда restore.
///
/// Формат правил (*.tsv, UTF-8): строки "КЛЮЧ&lt;TAB&gt;новый текст[&lt;TAB&gt;ожидаемый старый текст]".
/// "#" — комментарий, "@slot en" — какой языковой слот заменяется (по умолчанию en).
/// В тексте допустимы escape-последовательности \n и \t.
/// Ожидаемый старый текст — страховка от смены версии: при несовпадении правило пропускается.
/// </summary>
public static class Program
{
    const string StringEntry = "data/database/string.dat";
    const string SettingEntry = "data/database/gamesetting.dat";
    const string BackupFile = "vits_backup.json";

    static readonly HashSet<string> Commands = ["dump", "apply", "restore", "selftest", "list", "extract"];

    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        try
        {
            // Без аргументов (двойной клик по exe в папке игры) — сразу установка перевода.
            if (args.Length == 0) return Interactive();
            if (args[0] is "/?" or "-?" or "-h" or "--help" or "help") { Usage(); return 0; }
            // Команда первой — папка игры = папка exe; иначе первый аргумент — папка игры, затем команда.
            string game = AppContext.BaseDirectory;
            string[] rest = args;
            if (!Commands.Contains(args[0].ToLowerInvariant()))
            {
                if (args.Length < 2) return Usage();
                game = args[0];
                rest = args[1..];
            }
            var a = rest[1..];
            return rest[0].ToLowerInvariant() switch
            {
                "dump" when a.Length == 1 => Dump(game, a[0]),
                "apply" => ApplyCmd(game, a),
                "restore" when a.Length == 0 => Restore(game),
                "selftest" when a.Length == 0 => SelfTest(game),
                "list" when a.Length == 0 => List(DataDat(game)),
                "extract" when a.Length == 2 => Extract(DataDat(game), a[0], a[1]),
                _ => Usage(),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ОШИБКА: {ex.Message}");
            return 2;
        }
    }

    static int Interactive()
    {
        int rc;
        try
        {
            string game = AppContext.BaseDirectory;
            if (!File.Exists(DataDat(game)))
                throw new FileNotFoundException($"Рядом с программой нет data.dat. Положите vitstranslator.exe и папку TranslateRules в папку игры (рядом с village.exe).\n" + $"Текущая папка: {game}");
            Console.WriteLine($"Папка игры: {game}\n");
            rc = ApplyCmd(game, []);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ОШИБКА: {ex.Message}");
            rc = 2;
        }
        Console.WriteLine("\nНажмите Enter для выхода.");
        Console.ReadLine();
        return rc;
    }

    static int Usage()
    {
        Console.WriteLine("""
            vitstranslator.exe                      установить перевод (папка игры = папка с exe)
            vitstranslator.exe restore              откатить перевод
            vitstranslator.exe apply [--lang <имя>] [--dry]
                                                    применить перевод из TranslateRules\<имя>
                                                    (если перевод один — выбирается сам; --dry: только показать)
            vitstranslator.exe dump <out.tsv>       выгрузить все строки (ключ, EN)
            vitstranslator.exe selftest | list | extract <entry> <out>

            Другая папка игры: vitstranslator.exe <gameDir> <команда> ...
            Справка: vitstranslator.exe /?
            """);
        return 1;
    }

    static string DataDat(string gameDir) => Path.Combine(gameDir, "data.dat");

    static byte[] ReadEntry(string archive, FafEntry e)
    {
        using var fs = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
        fs.Seek(e.Offset, SeekOrigin.Begin);
        var buf = new byte[e.Size];
        fs.ReadExactly(buf);
        return buf;
    }

    static FafEntry Find(FafArchive arc, string name) =>
        arc.Entries.FirstOrDefault(x => x.Name == name) ?? throw new FileNotFoundException($"Записи нет в архиве: {name}");

    static int Dump(string gameDir, string outFile)
    {
        var arc = FafArchive.Open(DataDat(gameDir));
        var t = StringTable.Parse(ReadEntry(arc.Path, Find(arc, StringEntry)));
        var sb = new StringBuilder("# ключ<TAB>EN\n@table string\n@slot en\n");
        foreach (var r in t.Rows) sb.Append(r.Slots[0]).Append('\t').Append(Esc(r.Slots[2])).Append('\n');
        var gs = GameSettingTable.Parse(ReadEntry(arc.Path, Find(arc, SettingEntry)));
        sb.Append("@table gamesetting\n@slot en\n");
        foreach (var g in gs.Groups) sb.Append(g.Id).Append('\t').Append(Esc(gs.Get(g, 2))).Append('\n');
        File.WriteAllText(outFile, sb.ToString(), new UTF8Encoding(false));
        Console.WriteLine($"Строк: string {t.Rows.Count}, gamesetting {gs.Groups.Count} -> {outFile}");
        return 0;
    }

    static int ApplyCmd(string gameDir, string[] a)
    {
        bool dry = false;
        string? lang = null;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] == "--dry") dry = true;
            else if (a[i] == "--lang" && i + 1 < a.Length) lang = a[++i];
            else return Usage();
        }
        string root = Path.Combine(AppContext.BaseDirectory, "TranslateRules");
        if (!Directory.Exists(root)) throw new DirectoryNotFoundException($"Нет папки переводов: {root}");
        var langs = Directory.GetDirectories(root).Select(Path.GetFileName).OfType<string>().Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (langs.Count == 0) throw new InvalidOperationException($"В {root} нет ни одного перевода (подпапок).");
        if (lang == null)
        {
            if (langs.Count > 1)
            {
                Console.Error.WriteLine("Переводов несколько, укажите --lang <имя>: " + string.Join(", ", langs));
                return 1;
            }
            lang = langs[0];
        }
        else if (!langs.Contains(lang, StringComparer.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"Перевод «{lang}» не найден. Доступны: " + string.Join(", ", langs));
            return 1;
        }
        else lang = langs.First(x => x.Equals(lang, StringComparison.OrdinalIgnoreCase));
        Console.WriteLine($"Перевод: {lang}");
        return Apply(gameDir, Path.Combine(root, lang), dry);
    }

    static int Apply(string gameDir, string rulesDir, bool dry)
    {
        string backupPath = Path.Combine(gameDir, BackupFile);
        if (File.Exists(backupPath) && !dry)
        {
            Console.WriteLine("Найден прежний патч — сначала откатываю.");
            Restore(gameDir);
        }

        var arc = FafArchive.Open(DataDat(gameDir));
        var table = StringTable.Parse(ReadEntry(arc.Path, Find(arc, StringEntry)));
        var byKey = table.Rows.ToDictionary(r => r.Slots[0], StringComparer.Ordinal);
        var settings = GameSettingTable.Parse(ReadEntry(arc.Path, Find(arc, SettingEntry)));
        int applied = 0, missing = 0, mismatch = 0, settingsApplied = 0, ptrApplied = 0;
        var ptrs = new Dictionary<string, PtrTable>();

        foreach (var file in Directory.GetFiles(rulesDir, "*.tsv", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            int slot = 2;
            string tbl = "string";
            int ln = 0;
            foreach (var raw in File.ReadLines(file, Encoding.UTF8))
            {
                ln++;
                if (raw.Length == 0 || raw[0] == '#') continue;
                if (raw.StartsWith("@slot ")) { slot = StringTable.SlotIndex(raw[6..].Trim()); continue; }
                if (raw.StartsWith("@table ")) { tbl = raw[7..].Trim(); continue; }

                var p = raw.Split('\t');
                if (p.Length < 2) { Console.WriteLine($"  {Path.GetFileName(file)}:{ln}: неверная строка"); continue; }

                if (tbl == "gamesetting")
                {
                    if (!settings.TryGet(p[0], out var g)) { missing++; Console.WriteLine($"  нет в этой версии: {p[0]}"); continue; }
                    if (p.Length >= 3 && Unesc(p[2]) != settings.Get(g, slot))
                    {
                        mismatch++; Console.WriteLine($"  текст в игре изменился, пропуск: {p[0]}"); continue;
                    }
                    settings.Set(g, slot, Unesc(p[1]));
                    applied++; settingsApplied++;
                    continue;
                }
                if (tbl != "string")
                {
                    if (!ptrs.TryGetValue(tbl, out var pt))
                    {
                        string en = $"data/database/{tbl}.dat";
                        if (!arc.Entries.Any(x => x.Name == en)) { Console.WriteLine($"  {Path.GetFileName(file)}:{ln}: неизвестная таблица {tbl}"); continue; }
                        ptrs[tbl] = pt = PtrTable.Parse(ReadEntry(arc.Path, Find(arc, en)));
                    }
                    if (!pt.TryResolve(p[0], out int pos)) { missing++; continue; }
                    if (p.Length >= 3 && Unesc(p[2]) != pt.Get(pos)) { mismatch++; continue; }
                    pt.Set(pos, Unesc(p[1]));
                    applied++; ptrApplied++;
                    continue;
                }
                if (!byKey.TryGetValue(p[0], out var row))
                {
                    missing++;
                    Console.WriteLine($"  нет в этой версии: {p[0]}");
                    continue;
                }
                if (p.Length >= 3 && Unesc(p[2]) != row.Slots[slot])
                {
                    mismatch++;
                    Console.WriteLine($"  текст в игре изменился, пропуск: {p[0]}");
                    continue;
                }
                row.Slots[slot] = Unesc(p[1]);
                applied++;
            }
        }

        Console.WriteLine($"Применено: {applied} (настройки: {settingsApplied}), нет в версии: {missing}, не совпал оригинал: {mismatch}");
        if (dry || applied == 0) return 0;

        var items = new List<(string, byte[])>();
        if (applied > settingsApplied + ptrApplied) items.Add((StringEntry, table.Serialize()));
        if (settingsApplied > 0) items.Add((SettingEntry, settings.Serialize()));
        foreach (var (n, t) in ptrs) items.Add(($"data/database/{n}.dat", t.Serialize()));
        var (orig, len) = arc.PatchMany(items);
        File.WriteAllText(backupPath, JsonSerializer.Serialize(new Backup(len, [.. orig.Select(o => new BackupEntry(o.Name, Convert.ToHexString(o.Record)))])));
        Console.WriteLine($"Готово: +{items.Sum(i => i.Item2.Length)} байт в конце data.dat ({items.Count} зап.). Откат: restore.");
        return 0;
    }

    static int Restore(string gameDir)
    {
        string backupPath = Path.Combine(gameDir, BackupFile);
        if (!File.Exists(backupPath)) { Console.WriteLine("Патч не применялся (нет vits_backup.json)."); return 0; }
        var b = JsonSerializer.Deserialize<Backup>(File.ReadAllText(backupPath))!;
        FafArchive.Open(DataDat(gameDir)).RestoreMany(b.Entries?.Select(e => (e.Name, Convert.FromHexString(e.Record))) ?? [(b.Entry!, Convert.FromHexString(b.Record!))], b.Length);
        File.Delete(backupPath);
        Console.WriteLine("Откат выполнен.");
        return 0;
    }

    static int SelfTest(string gameDir)
    {
        var arc = FafArchive.Open(DataDat(gameDir));
        byte[] orig = ReadEntry(arc.Path, Find(arc, StringEntry));
        bool same = StringTable.Parse(orig).Serialize().AsSpan().SequenceEqual(orig);
        if (!same) { var n = StringTable.Parse(orig).Serialize(); int i = 0; while (i < Math.Min(n.Length, orig.Length) && n[i] == orig[i]) i++; Console.WriteLine($"len {n.Length} vs {orig.Length}, первое различие @{i}"); }
        Console.WriteLine(same ? "OK: string.dat перезаписывается побайтно идентично." : "ОШИБКА: сериализация отличается.");
        return same ? 0 : 3;
    }

    static int List(string archive)
    {
        var arc = FafArchive.Open(archive);
        Console.WriteLine($"{arc.Path}: записей {arc.Entries.Count}");
        foreach (var e in arc.Entries) Console.WriteLine($"{e.Size,12}  @{e.Offset,-12}  {e.Name}");
        return 0;
    }

    static int Extract(string archive, string entry, string outFile)
    {
        var arc = FafArchive.Open(archive);
        File.WriteAllBytes(outFile, ReadEntry(archive, Find(arc, entry)));
        return 0;
    }

    static string Esc(string s) => s.Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\t", "\\t");

    static string Unesc(string s)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < s.Length; i++)
        {
            if (s[i] == '\\' && i + 1 < s.Length)
            {
                char c = s[++i];
                sb.Append(c switch { 'n' => '\n', 't' => '\t', _ => c });
            }
            else sb.Append(s[i]);
        }
        return sb.ToString();
    }

    sealed record BackupEntry(string Name, string Record);
    sealed record Backup(long Length, List<BackupEntry>? Entries = null, string? Entry = null, string? Record = null);
}
