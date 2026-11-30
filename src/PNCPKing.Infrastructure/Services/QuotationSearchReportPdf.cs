using System.Globalization;
using PNCPKing.Core.Quotations;
using PNCPKing.Core.Models;
using SkiaSharp;

namespace PNCPKing.Infrastructure.Services;

public static class QuotationSearchReportPdf
{
    private static readonly CultureInfo Br = CultureInfo.GetCultureInfo("pt-BR");
    public static string Title(bool analytic) => $"Relatório {(analytic ? "analítico" : "sintético")} de pesquisas";
    private static string Outcome(SearchEntry e)
    {
        if (!e.Started) return "Trecho previsto, sem execução observada.";
        var message = e.LocalZero ? "Retorno zero no recorte local concluído." : e.Count > 0
            ? $"{e.Count} candidato(s) retornado(s)." : "Retorno indeterminado.";
        if (e.Partial) message += " Pesquisa incompleta.";
        if (!e.Exhausted) message += " Fim do recorte não confirmado.";
        return e.Limitation.Length == 0 ? message : message + " " + e.Limitation;
    }

    public const int ResultsPerVolume = 2048;
    private const int CriteriaPerVolume = 512;
    public static bool NeedsVolumes(SearchReport report, bool analytic) => analytic &&
        (report.CriterionCount > CriteriaPerVolume || report.AllEntries().Sum(e => (long)e.Count) > ResultsPerVolume);

    private sealed record Block(string[] Lines, SearchEntry? Entry = null, bool Candidate = false, bool Criterion = false);
    private static string Range(SearchEntry e)
    {
        var f = e.Filter;
        var sort = f.Sort switch { SearchSort.Newest => "mais recentes", SearchSort.Nearest => "mais próximas", _ => "relevância" };
        var size = f.MainPrices ? $"leitura local por ordem de descoberta, até {f.BatchSize} preços por página" : $"{f.BatchSize} lote(s) de 50 contratações";
        return $"{f.Geography} · {f.From:dd/MM/yyyy} a {f.To:dd/MM/yyyy} · {sort} · {size}";
    }
    private static string Limits(SearchEntry e) =>
        $"Valor unitário mínimo: {Money(e.Filter.Minimum)} · máximo: {Money(e.Filter.Maximum)}";
    private static string Period(SearchReport report) =>
        $"Período observado de {report.Start:dd/MM/yyyy HH:mm:ss zzz} a {report.End:dd/MM/yyyy HH:mm:ss zzz}.";

    // Large reports use a private scratch index only during rendering. No application connection enters here.
    private sealed class SummaryIndex : IDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), "PNCPKing-resumo-" + Guid.NewGuid().ToString("N") + ".tmp");
        private readonly Microsoft.Data.Sqlite.SqliteConnection _db;
        private readonly Microsoft.Data.Sqlite.SqliteCommand _item, _prompt;
        private readonly Microsoft.Data.Sqlite.SqliteTransaction _transaction;
        public SummaryIndex()
        {
            _db = new(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = _path, Pooling = false }.ToString());
            try
            {
                _db.Open();
                using var setup = _db.CreateCommand();
                setup.CommandText = """
                    PRAGMA journal_mode=OFF;
                    PRAGMA synchronous=OFF;
                    PRAGMA cache_size=-256;
                    CREATE TABLE item(id BLOB PRIMARY KEY) WITHOUT ROWID;
                    CREATE TABLE prompt(id BLOB, area TEXT, text TEXT, label TEXT, ran INTEGER, UNIQUE(id,area,text));
                    """;
                setup.ExecuteNonQuery();
                _transaction = _db.BeginTransaction();
                _item = Statement("INSERT OR IGNORE INTO item VALUES($id)", "$id");
                _prompt = Statement("""
                    INSERT INTO prompt VALUES($id,$area,$text,$label,$ran)
                    ON CONFLICT(id,area,text) DO UPDATE SET ran=MAX(ran,excluded.ran)
                    """, "$id", "$area", "$text", "$label", "$ran");
            }
            catch { _db.Dispose(); File.Delete(_path); throw; }
        }
        private Microsoft.Data.Sqlite.SqliteCommand Statement(string sql, params string[] names)
        {
            var command = _db.CreateCommand();
            command.Transaction = _transaction;
            command.CommandText = sql;
            foreach (var name in names) command.Parameters.Add(new Microsoft.Data.Sqlite.SqliteParameter { ParameterName = name });
            command.Prepare();
            return command;
        }
        public void Add(SearchEntry e, bool analytic)
        {
            if (e.Started)
            {
                _item.Parameters[0].Value = e.ItemId;
                _item.ExecuteNonQuery();
            }
            if (!analytic || e.Saved.Length == 0) return;
            _prompt.Parameters[0].Value = e.ItemId;
            _prompt.Parameters[3].Value = e.Item;
            void Store(string area, string text, int ran)
            {
                _prompt.Parameters[1].Value = area; _prompt.Parameters[2].Value = text; _prompt.Parameters[4].Value = ran;
                _prompt.ExecuteNonQuery();
            }
            if (e.Started && !e.Filter.MainPrices) Store(e.Filter.Area, e.Filter.Text, 1);
            foreach (var saved in e.Saved) Store(saved.Area, saved.Text, 0);
        }
        public long Count()
        {
            using var command = Statement("SELECT COUNT(*) FROM item");
            return (long)command.ExecuteScalar()!;
        }
        public IEnumerable<Block> Pending()
        {
            using var command = Statement("SELECT label,area,text FROM prompt WHERE ran=0 ORDER BY rowid");
            using var reader = command.ExecuteReader();
            while (reader.Read()) yield return new([$"{reader.GetString(0)} · {reader.GetString(1)}",
                $"Prompt salvo sem execução observada no recorte: {reader.GetString(2)}"]);
        }
        public void Dispose()
        {
            _item.Dispose(); _prompt.Dispose(); _transaction.Dispose(); _db.Dispose(); File.Delete(_path);
        }
    }

    private static IEnumerable<Block> Blocks(SearchReport report, bool analytic, CancellationToken token = default)
    {
        using var index = report.CriterionCount > QuotationSearchJournal.MaxCriteria ? new SummaryIndex() : null;
        var items = new HashSet<Guid>();
        int started = 0, zeros = 0, candidates = 0, incomplete = 0, pending = 0;
        var examples = new SortedDictionary<int, SearchEntry>();
        bool zeroExample = false, hitExample = false, repeatExample = false, partialExample = false, pendingExample = false;
        (Guid Id, string Text)? firstHit = null;
        var sequence = 0;
        foreach (var e in report.AllEntries())
        {
            token.ThrowIfCancellationRequested();
            index?.Add(e, analytic);
            if (e.Started) { started++; if (index == null) items.Add(e.ItemId); } else pending++;
            if (e.LocalZero) zeros++;
            if (e.Count > 0) candidates++;
            if (e.Started && e.Partial) incomplete++;
            if (!analytic)
            {
                if (e.LocalZero && !zeroExample) { examples[sequence] = e; zeroExample = true; }
                if (e.Count > 0 && !hitExample)
                {
                    examples[sequence] = e; hitExample = true; firstHit = (e.ItemId, e.Filter.Text);
                }
                else if (!repeatExample && e.Filter.MainPrices && e.Count > 0 && firstHit == (e.ItemId, e.Filter.Text))
                { examples[sequence] = e; repeatExample = true; }
                if (e.Started && e.Partial && !partialExample) { examples[sequence] = e; partialExample = true; }
                if (!e.Started && !pendingExample) { examples[sequence] = e; pendingExample = true; }
            }
            sequence++;
        }
        yield return new([report.Project, Period(report)]);
        if (report.Unrecorded > 0)
            yield return new(["Sessão parcial. O arquivo temporário falhou e há critérios sem registro. Os totais abrangem apenas as tentativas disponíveis."]);
        yield return new(["Origem: banco e cache locais. Cobertura limitada ao recorte disponível no computador na hora da busca."]);
        yield return new([$"{index?.Count() ?? items.Count} item(ns) pesquisado(s) · {started} tentativa(s) observada(s)",
            $"{zeros} com retorno zero · {candidates} com candidatos · {incomplete} incompleta(s) · {pending} trecho(s) sem execução."]);
        yield return new(["Buscas em Abrir item ou na tela principal com item escolhido. Na principal, cada trecho conta como uma tentativa ao iniciar e conserva os candidatos que retornou, inclusive os já exibidos por outro trecho. Resultados restaurados e recargas ficam fora da contagem. Textos abreviados terminam em …"]);
        if (!analytic && examples.Count > 0) yield return new(["Exemplos de critérios observados"]);

        foreach (var e in analytic ? report.AllEntries() : examples.Values)
        {
            var when = e.Started ? e.Time.ToString("dd/MM/yyyy HH:mm:ss zzz", Br) : "Previsto";
            yield return new([$"{when} · {e.Item}", $"{e.Filter.Area} · {e.Filter.Text}", Outcome(e)], e, Criterion: true);
            if (report.Notes.TryGetValue(e.ItemId, out var note) && !string.IsNullOrWhiteSpace(note)) yield return new(["Nota do item: " + note], e);
            if (!analytic || !e.Started) continue;
            if (e.Actions > 1) yield return new([$"{e.Actions - 1} continuação(ões) com os mesmos critérios nesta tentativa."], e);
            yield return new([Range(e), Limits(e)], e);
            var n = 0;
            foreach (var row in e.ReturnedResults())
                yield return new([$"{++n}. {row.Description}", $"Valor unitário: {Money(row.Value)}   Data: {row.Date?.ToString("dd/MM/yyyy", Br) ?? "não informada"}" +
                    (row.Status.Length == 0 ? "" : "   " + row.Status)], e, Candidate: true);
            if (n != e.Count) throw new InvalidDataException($"O arquivo temporário devolveu {n} de {e.Count} linhas para {e.Item}. O destino foi preservado.");
        }
        if (!analytic) yield break;
        if (index != null)
        {
            foreach (var b in index.Pending()) yield return b;
            yield break;
        }
        var seen = report.AllEntries().Where(e => e.Started && !e.Filter.MainPrices && e.Saved.Length != 0)
            .Select(e => (e.ItemId, e.Filter.Area, e.Filter.Text)).ToHashSet();
        foreach (var e in report.AllEntries())
            foreach (var prompt in e.Saved)
                if (seen.Add((e.ItemId, prompt.Area, prompt.Text)))
                    yield return new([$"{e.Item} · {prompt.Area}", $"Prompt salvo sem execução observada no recorte: {prompt.Text}"]);
    }

    private static string Money(decimal? value) => value is null ? "não informado" : "R$ " + value.Value.ToString("N4", Br);

    public static string Preview(SearchReport report, bool analytic)
    {
        var lines = Blocks(report, analytic).SelectMany(b => b.Lines.Append("")).Take(46).ToList();
        if (lines.Count == 46) lines[^1] = "A prévia termina aqui. O PDF contém o restante do relatório.";
        return string.Join(Environment.NewLine, lines);
    }

    public static void Write(string path, SearchReport report, bool analytic, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                if (analytic && string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase))
                    WriteVolumes(stream, report, token);
                else
                    Render(stream, Title(analytic), Blocks(report, analytic, token), token);
            }
            token.ThrowIfCancellationRequested();
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static void WriteVolumes(Stream output, SearchReport report, CancellationToken token)
    {
        using var zip = new System.IO.Compression.ZipArchive(output, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true);
        using var blocks = Blocks(report, true, token).GetEnumerator();
        var more = blocks.MoveNext();
        for (var volume = 1; more; volume++)
        {
            token.ThrowIfCancellationRequested();
            var file = zip.CreateEntry($"Pesquisas-analitico-volume-{volume:D4}.pdf", System.IO.Compression.CompressionLevel.NoCompression);
            using var stream = file.Open();
            Render(stream, $"{Title(true)} · Volume {volume}", NextVolume(volume), token);
        }

        IEnumerable<Block> NextVolume(int number)
        {
            if (number > 1)
            {
                yield return new([report.Project, Period(report), "Origem: banco e cache locais. Continuação do período observado."]);
                if (blocks.Current is { Candidate: true, Entry: { } e })
                    yield return new([$"{e.Time:dd/MM/yyyy HH:mm:ss zzz} · {e.Item}", $"{e.Filter.Area} · {e.Filter.Text}", Range(e), Limits(e)]);
            }
            int lines = 0, criteria = 0;
            while (more)
            {
                var b = blocks.Current;
                if ((b.Candidate && lines == ResultsPerVolume) || (b.Criterion && criteria == CriteriaPerVolume)) yield break;
                if (b.Candidate) lines++;
                if (b.Criterion) criteria++;
                yield return b;
                more = blocks.MoveNext();
            }
        }
    }

    private static void Render(Stream output, string title, IEnumerable<Block> blocks, CancellationToken token)
    {
        using var document = SKDocument.CreatePdf(output) ?? throw new IOException("Não foi possível criar o PDF.");
        using var type = SKTypeface.FromFamilyName("Arial");
        using var body = new SKFont(type, 10);
        using var heading = new SKFont(type, 17);
        using var ink = new SKPaint { Color = new SKColor(35, 47, 57), IsAntialias = true };
        SKCanvas? canvas = null;
        float y = 0;
        var page = 0;
        foreach (var block in blocks)
        {
            token.ThrowIfCancellationRequested();
            var lines = block.Lines.SelectMany(line => Wrap(line, body, 509)).ToArray();
            if (canvas == null || y + lines.Length * 14 > 788)
            {
                if (canvas != null) document.EndPage();
                canvas = document.BeginPage(595, 842);
                canvas.DrawText(title, 40, 45, SKTextAlign.Left, heading, ink);
                canvas.DrawLine(40, 57, 555, 57, ink);
                canvas.DrawText($"PNCP King   ·   Página {++page}", 40, 813, SKTextAlign.Left, body, ink);
                y = 80;
            }
            foreach (var line in lines)
            {
                canvas.DrawText(line, 43, y, SKTextAlign.Left, body, ink);
                y += 14;
            }
            y += 5;
        }
        document.EndPage();
        document.Close();
    }

    private static IEnumerable<string> Wrap(string value, SKFont font, float width)
    {
        var start = 0;
        while (start < value.Length)
        {
            var end = start + (int)font.BreakText(value[start..], width);
            if (end <= start) end = start + 1;
            if (end < value.Length)
            {
                var space = value.LastIndexOf(' ', end, end - start);
                if (space > start && end - space < 25) end = space;
                if (char.IsHighSurrogate(value[end - 1])) end--;
            }
            yield return value[start..end];
            start = end;
            while (start < value.Length && value[start] == ' ') start++;
        }
    }
}
