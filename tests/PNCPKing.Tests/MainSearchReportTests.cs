using PNCPKing.Core.Models;
using PNCPKing.Core.Interfaces;
using System.Reflection;
using PNCPKing.Core.Quotations;
using PNCPKing.Core.Search;
using PNCPKing.Infrastructure.Data;
using PNCPKing.Infrastructure.Services;
using UglyToad.PdfPig;
using Microsoft.Data.Sqlite;

namespace PNCPKing.Tests;

public sealed class MainSearchReportTests
{
    private static SearchQuery Query(string text) => new(text, SearchGeoFilter.All,
        DateOnly.FromDateTime(DateTime.Today.AddDays(-10)), DateOnly.FromDateTime(DateTime.Today));

    [Fact]
    public async Task ExplicitItemKeepsIndependentOrderRepeatedCandidatesAndPendingPartsInBothPdfs()
    {
        await using var db = await MainSearchLocalSequenceTests.SeedAsync(3);
        var repo = new SqlitePriceCacheRepository(db.Repository.DatabasePath);
        var journal = new QuotationSearchJournal();
        var quotations = new SqliteQuotationRepository(db.Repository.DatabasePath);
        var project = (await quotations.CreateProjectAsync("Cotação fictícia · vínculo explícito")).Id;
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        await quotations.SaveSampleAsync(project, a, new QuotationLineInput("Item fictício A", 1, "un", null, null), []);
        await quotations.SaveSampleAsync(project, b, new QuotationLineInput("Item fictício B", 1, "un", null, null), []);
        Assert.True(journal.Start(project, "Cotação fictícia · vínculo explícito"));
        var query = Query("inexistente + café + café + açúcar");
        var parts = SearchText.ParseMainCriteria(query.Text);
        Assert.Null(journal.BeginMain(Guid.NewGuid(), a, "fora", query, parts, true));
        var run = journal.BeginMain(project, a, "Item fictício A", query, parts, true);
        var sequence = new MainSearchLocalSequence(repo, query, parts);
        var first = await sequence.LoadNextAsync(null, null, observation: run);
        var repeat = await sequence.LoadNextAsync(null, null, observation: run);
        Assert.Equal(first!.Rows, repeat!.Rows);
        var singleItem = journal.Latest(project, a)!;
        Assert.Equal(4, singleItem.Snapshot().Entries.Length);
        Assert.Equal(3, singleItem.Snapshot().Entries[2].Count);
        singleItem.SetNote("Nota facultativa do ensaio");
        run!.Close("Outra pesquisa iniciou.");
        async Task Next(Guid item, string label, string text, bool cacheComplete)
        {
            var next = Query(text);
            var expressions = SearchText.ParseMainCriteria(text);
            var captured = journal.BeginMain(project, item, label, next, expressions, cacheComplete);
            var engine = new MainSearchLocalSequence(repo, next, expressions);
            await engine.LoadNextAsync(null, null, observation: captured);
            captured!.Close("Outra pesquisa iniciou.");
        }
        await Next(a, "Item fictício A", "açúcar", true);
        await Next(b, "Item fictício B", "semretorno", false);
        var report = journal.Snapshot(journal.Stop(project)!);
        Assert.Equal([a,a,a,a,a,b], report.Entries.Select(e => e.ItemId));
        Assert.Equal(["inexistente","café","café","açúcar","açúcar","semretorno"], report.Entries.Select(e => e.Filter.Text));
        Assert.True(report.Entries[0].LocalZero);
        Assert.Equal([0,3,3,0,3,0], report.Entries.Select(e => e.Count));
        Assert.Equal(report.Entries[1].Results, report.Entries[2].Results);
        Assert.False(report.Entries[3].Started);
        Assert.False(report.Entries[3].LocalZero);
        Assert.True(report.Entries[5].Started && report.Entries[5].Partial);
        Assert.False(report.Entries[5].LocalZero);
        Assert.Contains("busca 2", report.Entries[4].Filter.Area);
        Assert.Contains("busca 3", report.Entries[5].Filter.Area);

        var dir = Environment.GetEnvironmentVariable("PNCPKING_REPORT_EXAMPLES") ?? db.Directory;
        Directory.CreateDirectory(dir);
        if (Environment.GetEnvironmentVariable("PNCPKING_MAIN_UI_FIXTURE") is { Length: > 0 } target)
        {
            using var source = new SqliteConnection($"Data Source={db.Repository.DatabasePath};Mode=ReadOnly");
            using var destination = new SqliteConnection($"Data Source={target}");
            source.Open();
            destination.Open();
            source.BackupDatabase(destination);
        }
        foreach (var analytic in new[] { false, true })
        {
            var path = Path.Combine(dir, analytic ? "principal-analitico.pdf" : "principal-sintetico.pdf");
            QuotationSearchReportPdf.Write(path, report, analytic);
            using var pdf = PdfDocument.Open(path);
            var text = string.Concat(pdf.GetPages().Select(p => p.Text));
            foreach (var term in new[] { "1 com retorno zero", "3 com candidatos", "1 incompleta(s)", "1 trecho(s) sem execução",
                "trecho 2/4", "trecho 3/4", "Retorno zero", "3 candidato(s) retornado(s)", "Trecho previsto",
                "Retorno indeterminado", "cobertura do cache", "Item fictício A", "Item fictício B" })
                Assert.Contains(term, text);
            if (analytic) { Assert.Contains("Café torrado", text); Assert.Contains("50,0000", text); }
        }
    }

    [Fact]
    public async Task CancelledPartialPageKeepsDeliveredCandidatesAndContinuationUsesOnlyNewRows()
    {
        await using var db = await MainSearchLocalSequenceTests.SeedAsync(75);
        var repo = new SqlitePriceCacheRepository(db.Repository.DatabasePath);
        var journal = new QuotationSearchJournal();
        var project = Guid.NewGuid();
        var item = Guid.NewGuid();
        journal.Start(project, "Ensaio");
        var query = Query("café + açúcar");
        var parts = SearchText.ParseMainCriteria(query.Text);
        var run = journal.BeginMain(project, item, "A", query, parts, true);
        var sequence = new MainSearchLocalSequence(repo, query, parts);
        using var ct = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sequence.LoadNextAsync(null, null,
            (_, page) => { if (page.Rows.Count > 0) ct.Cancel(); }, ct.Token, run));
        await sequence.LoadNextAsync(null, null, observation: run);
        var report = journal.Snapshot(journal.Stop(project)!);
        Assert.Equal(51, report.Entries[0].Count);
        Assert.True(report.Entries[0].Partial);
        Assert.False(report.Entries[0].Exhausted);
        Assert.Equal(2, report.Entries[0].Actions);
        Assert.False(report.Entries[1].Started);
        // Delivery after the cut cannot populate or exhaust the frozen period.
        await sequence.LoadNextAsync(null, null, observation: run);
        var again = journal.Snapshot(Assert.Single(journal.Periods(project)));
        Assert.Equal(0, again.Entries[1].Count);
        Assert.False(again.Entries[1].LocalZero);
    }

    public class ReadProbe : DispatchProxy
    {
        public object?[]? Last;
        public int Calls;
        public Task<PriceCacheLocalPage> Reply = Task.FromResult(new PriceCacheLocalPage([], 1, 50, false, 0, []));
        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            Assert.Equal("SearchLocalAfterAsync", method!.Name);
            Last = args;
            Calls++;
            return Reply;
        }
    }

    [Fact]
    public async Task UncheckedForwardsTheOriginalTaskSinkQueryAndCursorOnceAndFailureIsIndeterminate()
    {
        var repository = DispatchProxy.Create<IPriceCacheRepository, ReadProbe>();
        var probe = (ReadProbe)repository;
        var query = Query("fictício");
        var parts = SearchText.ParseMainCriteria(query.Text);
        var cursor = new PriceCacheLocalCursor(1, 0, 0, 0, "2026", "fictício", 1, 1, 1);
        var sink = new Progress<PriceCacheLocalProgress>();
        var first = MainSearchReportPage.ReadAsync(repository, query, parts[0], 1m, 5m, cursor, 50, sink, default, null);
        Assert.Same(probe.Reply, first);
        Assert.Equal(1, probe.Calls);
        Assert.Same(query, probe.Last![0]);
        Assert.Same(parts[0], probe.Last[1]);
        Assert.Same(cursor, probe.Last[4]);
        Assert.Same(sink, probe.Last[7]);
        var project = Guid.NewGuid();
        var journal = new QuotationSearchJournal();
        journal.Start(project, "Fictícia");
        var run = journal.BeginMain(project, Guid.NewGuid(), "Item", query, parts, true);
        probe.Reply = Task.FromException<PriceCacheLocalPage>(new IOException("Falha fictícia"));
        await Assert.ThrowsAsync<IOException>(() => MainSearchReportPage.ReadAsync(repository, query, parts[0],
            1m, 5m, null, 50, sink, default, run));
        var period = journal.Stop(project)!;
        var report = journal.Snapshot(period);
        var failed = Assert.Single(report.Entries);
        Assert.False(failed.LocalZero);
        Assert.True(failed.Partial);
        Assert.Equal(2, probe.Calls);
        foreach (var analytic in new[] { false, true })
        {
            var text = QuotationSearchReportPdf.Preview(report, analytic);
            Assert.Contains("Retorno indeterminado", text);
            Assert.Contains("Falha na leitura", text);
        }
    }

    [Fact]
    public async Task EmptyPendingPageTimeoutFailureAndLateDeliveryHaveNoConclusiveZeroInBothPdfs()
    {
        var repository = DispatchProxy.Create<IPriceCacheRepository, ReadProbe>();
        var probe = (ReadProbe)repository;
        var sink = new Progress<PriceCacheLocalProgress>();
        var project = Guid.NewGuid();
        var item = Guid.NewGuid();
        var journal = new QuotationSearchJournal();
        journal.Start(project, "Cotação fictícia de interrupções");
        async Task Read(string text, Task<PriceCacheLocalPage> reply)
        {
            var query = Query(text);
            var parts = SearchText.ParseMainCriteria(text);
            var run = journal.BeginMain(project, item, "Item de ensaio", query, parts, true);
            probe.Reply = reply;
            await MainSearchReportPage.ReadAsync(repository, query, parts[0], null, null, null, 50, sink, default, run);
        }
        await Read("paginapendente", Task.FromResult(new PriceCacheLocalPage([], 1, 50, true, 0, [])));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Read("cancelamento", Task.FromCanceled<PriceCacheLocalPage>(new CancellationToken(true))));
        await Assert.ThrowsAsync<TimeoutException>(() => Read("timeout", Task.FromException<PriceCacheLocalPage>(new TimeoutException())));
        await Assert.ThrowsAsync<IOException>(() => Read("falhadisco", Task.FromException<PriceCacheLocalPage>(new IOException())));
        var late = new TaskCompletionSource<PriceCacheLocalPage>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = Read("troca", late.Task);
        journal.Leave(project);
        late.SetResult(new PriceCacheLocalPage([], 1, 50, false, 0, []));
        await pending;
        var report = journal.Snapshot(Assert.Single(journal.Periods(project)));
        Assert.Equal(5, report.Entries.Length);
        Assert.All(report.Entries, e => { Assert.True(e.Started && e.Partial); Assert.False(e.LocalZero); });
        var dir = Environment.GetEnvironmentVariable("PNCPKING_REPORT_EXAMPLES") ?? Path.GetTempPath();
        foreach (var analytic in new[] { false, true })
        {
            var temporary = Environment.GetEnvironmentVariable("PNCPKING_REPORT_EXAMPLES") == null;
            var path = Path.Combine(dir, temporary ? Path.GetRandomFileName() : analytic ? "interrupcoes-analitico.pdf" : "interrupcoes-sintetico.pdf");
            try
            {
                Directory.CreateDirectory(dir);
                QuotationSearchReportPdf.Write(path, report, analytic);
                using var pdf = PdfDocument.Open(path);
                var text = string.Concat(pdf.GetPages().Select(p => p.Text));
                Assert.Contains("0 com retorno zero", text);
                Assert.Contains("5 incompleta(s)", text);
                Assert.Contains("Retorno indeterminado", text);
                if (analytic) foreach (var e in report.Entries) Assert.Contains(e.Filter.Text, text);
            }
            finally { if (temporary) File.Delete(path); }
        }
    }

    [Fact]
    public void ChangedRangeOrProjectNeverTurnsAStoppedPageIntoAZero()
    {
        var journal = new QuotationSearchJournal();
        var project = Guid.NewGuid();
        var query = Query("fictício");
        var parts = SearchText.ParseMainCriteria(query.Text);
        Assert.Null(journal.BeginMain(project, Guid.NewGuid(), "Sem período", query, parts, true));
        journal.Start(project, "Cotação");
        var run = journal.BeginMain(project, Guid.NewGuid(), "Item", query, parts, true)!;
        var entry = run.BeginPage(0, query, 1m, 5m, 50)!;
        entry.End(false);
        Assert.Null(run.BeginPage(0, query, 2m, 5m, 50));
        entry.End(true);
        journal.Leave(project);
        var row = Assert.Single(journal.Snapshot(Assert.Single(journal.Periods(project))).Entries);
        Assert.False(row.LocalZero);
        Assert.True(row.Partial);
        Assert.Contains("recorte mudou", row.Limitation);
        Assert.Equal(1m, row.Filter.Minimum);
    }
}
