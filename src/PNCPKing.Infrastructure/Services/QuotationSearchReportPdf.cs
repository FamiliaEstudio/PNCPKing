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

    private static IEnumerable<string[]> Blocks(SearchReport report, bool analytic)
    {
        var entries = report.Entries;
        yield return [report.Project, $"Período observado de {report.Start:dd/MM/yyyy HH:mm:ss zzz} a {report.End:dd/MM/yyyy HH:mm:ss zzz}."];
        yield return ["Origem: banco e cache locais. Cobertura limitada ao recorte disponível no computador na hora da busca."];
        yield return [$"{entries.Where(e => e.Started).Select(e => e.ItemId).Distinct().Count()} item(ns) pesquisado(s) · " +
            $"{entries.Count(e => e.Started)} tentativa(s) observada(s)",
            $"{entries.Count(e => e.LocalZero)} com retorno zero · {entries.Count(e => e.Count > 0)} com candidatos · " +
            $"{entries.Count(e => e.Started && e.Partial)} incompleta(s) · {entries.Count(e => !e.Started)} trecho(s) sem execução."];
        if (report.Unrecorded > 0)
            yield return [$"Período parcial. {report.Unrecorded} critério(s) excederam o limite de registro e ficaram fora das contagens acima."];
        yield return ["Buscas em Abrir item ou na tela principal com item escolhido. Na principal, cada trecho conta como uma tentativa ao iniciar e conserva os candidatos que retornou, inclusive os já exibidos por outro trecho. Resultados restaurados e recargas ficam fora da contagem. Textos abreviados terminam em …"];
        if (!analytic && entries.Length > 0) yield return ["Exemplos de critérios observados"];
        foreach (var e in analytic ? entries.AsEnumerable() : Examples(entries))
        {
            var when = e.Started ? e.Time.ToString("dd/MM/yyyy HH:mm:ss zzz", Br) : "Previsto";
            yield return [$"{when} · {e.Item}", $"{e.Filter.Area} · {e.Filter.Text}", Outcome(e)];
            if (report.Notes.TryGetValue(e.ItemId, out var note) && !string.IsNullOrWhiteSpace(note)) yield return ["Nota do item: " + note];
            if (!analytic || !e.Started) continue;
            if (e.Actions > 1) yield return [$"{e.Actions - 1} continuação(ões) com os mesmos critérios nesta tentativa."];
            var f = e.Filter;
            var sort = f.Sort switch { SearchSort.Newest => "mais recentes", SearchSort.Nearest => "mais próximas", _ => "relevância" };
            var size = f.MainPrices ? $"leitura local por ordem de descoberta, até {f.BatchSize} preços por página" : $"{f.BatchSize} lote(s) de 50 contratações";
            yield return [$"{f.Geography} · {f.From:dd/MM/yyyy} a {f.To:dd/MM/yyyy} · {sort} · {size}",
                $"Valor unitário mínimo: {Money(f.Minimum)} · máximo: {Money(f.Maximum)}"];
            for (var i = 0; i < e.Results.Length; i++)
            {
                var result = e.Results[i];
                yield return [$"{i + 1}. {result.Description}", $"Valor unitário: {Money(result.Value)}   Data: {result.Date?.ToString("dd/MM/yyyy", Br) ?? "não informada"}" +
                    (result.Status.Length == 0 ? "" : "   " + result.Status)];
            }
            if (e.Results.Length < e.Count)
                yield return [$"Limite de memória: {e.Results.Length} de {e.Count} retornos detalhados. {e.Count - e.Results.Length} sem detalhe."];
        }
        if (!analytic) yield break;
        var seen = entries.Where(e => e.Started).Select(e => (e.ItemId, e.Filter.Area, e.Filter.Text)).ToHashSet();
        foreach (var e in entries)
            foreach (var prompt in e.Saved)
                if (seen.Add((e.ItemId, prompt.Area, prompt.Text)))
                    yield return [$"{e.Item} · {prompt.Area}", $"Prompt salvo sem execução observada no recorte: {prompt.Text}"];
    }

    private static IEnumerable<SearchEntry> Examples(SearchEntry[] entries)
    {
        var seen = new HashSet<(Guid, string)>();
        var examples = new HashSet<SearchEntry?>
        {
            entries.FirstOrDefault(e => e.LocalZero),
            entries.FirstOrDefault(e => e.Count > 0),
            entries.FirstOrDefault(e => e.Filter.MainPrices && e.Count > 0 && !seen.Add((e.ItemId, e.Filter.Text))),
            entries.FirstOrDefault(e => e.Started && e.Partial),
            entries.FirstOrDefault(e => !e.Started)
        };
        return entries.Where(examples.Contains);
    }

    private static string Money(decimal? value) => value is null ? "não informado" : "R$ " + value.Value.ToString("N4", Br);

    public static string Preview(SearchReport report, bool analytic)
    {
        var lines = Blocks(report, analytic).SelectMany(b => b.Append("")).Take(46).ToList();
        if (lines.Count == 46) lines[^1] = "A prévia termina aqui. O PDF contém o restante do relatório.";
        return string.Join(Environment.NewLine, lines);
    }

    public static void Write(string path, SearchReport report, bool analytic)
    {
        var temp = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var document = SKDocument.CreatePdf(stream) ?? throw new IOException("Não foi possível criar o PDF."))
            using (var type = SKTypeface.FromFamilyName("Arial"))
            using (var body = new SKFont(type, 10))
            using (var heading = new SKFont(type, 17))
            using (var ink = new SKPaint { Color = new SKColor(35, 47, 57), IsAntialias = true })
            {
                SKCanvas? canvas = null;
                float y = 0;
                var page = 0;
                foreach (var block in Blocks(report, analytic))
                {
                    var lines = block.SelectMany(line => Wrap(line, body, 509)).ToArray();
                    if (canvas == null || y + lines.Length * 14 > 788)
                    {
                        if (canvas != null) document.EndPage();
                        canvas = document.BeginPage(595, 842);
                        canvas.DrawText(Title(analytic), 40, 45, SKTextAlign.Left, heading, ink);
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
            File.Move(temp, path, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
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
