using System.IO.Compression;
using System.Text.RegularExpressions;
using PNCPKing.Core.Models;
using PNCPKing.Core.Quotations;
using PNCPKing.Core.Search;
using PNCPKing.Infrastructure.Services;
using UglyToad.PdfPig;

namespace PNCPKing.Tests;

public sealed partial class QuotationItemSearchTests
{
    [Fact]
    public async Task ReportVolumesKeepEveryReturnedRowInOrderAndCanBeRetriedAfterCancellation()
    {
        await using var db = await TestDatabase.CreateAsync();
        var journal = new QuotationSearchJournal();
        var project = Guid.NewGuid();
        var workspace = Workspace(Guid.NewGuid(), ItemSearchPromptSlot.Custom, "ensaio de volumes");
        Assert.True(journal.Start(project, "Ensaio de 4500 retornos"));
        var observation = QuotationItemObservation.Begin(journal, project, "Ensaio", "Item fictício", workspace, true)!;
        observation.Bind(workspace);
        var contract = Contract(1);
        var item = SearchItem(contract.PncpId);
        var day = new DateOnly(2026, 11, 28);
        var result = SearchResult(contract) with { ResultDate = day };
        for (var first = 1; first <= 4500; first += 50)
        {
            var page = Enumerable.Range(first, 50).Select(n => new ItemSearchRow(contract,
                item with { Description = $"LinhaEnsaio{n:D5}" }, result with { HomologatedUnitValueScaled = n },
                ItemSearchPriceState.Homologated, "", false)).ToArray();
            observation.Deliver(page, false);
            if (observation.PendingArchive is { } writer) await writer;
        }
        observation.Finish(workspace with { Checkpoint = new() { CandidateSetExhausted = true } });
        var report = journal.Snapshot(journal.Stop(project)!);
        var entry = Assert.Single(report.AllEntries());
        Assert.Equal(4500, entry.Count);
        Assert.Equal(4500, entry.DetailCount);
        Assert.Equal(QuotationSearchJournal.MaxPerCriterion, entry.Results.Length);
        Assert.False(entry.Partial);
        var ordered = Enumerable.Range(1, 4500).ToArray();
        var observed = entry.ReturnedResults().ToArray();
        Assert.Equal(ordered.Select(n => $"LinhaEnsaio{n:D5}"), observed.Select(r => r.Description));
        Assert.Equal(ordered.Select(n => (long?)n), observed.Select(r => r.ScaledValue));
        Assert.All(observed, r => Assert.Equal(day, r.Date));
        Assert.True(QuotationSearchReportPdf.NeedsVolumes(report, true));
        Assert.False(QuotationSearchReportPdf.NeedsVolumes(report, false));

        var path = Path.Combine(db.Directory, "volumes.zip");
        byte[] original = [4, 5, 7];
        await File.WriteAllBytesAsync(path, original);
        using (var cancel = new CancellationTokenSource())
        using (var watcher = new FileSystemWatcher(db.Directory, ".*.tmp"))
        {
            watcher.Created += (_, _) => cancel.Cancel();
            watcher.EnableRaisingEvents = true;
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                Task.Run(() => QuotationSearchReportPdf.Write(path, report, true, cancel.Token)));
        }
        Assert.Equal(original, await File.ReadAllBytesAsync(path));
        Assert.Empty(Directory.EnumerateFiles(db.Directory, ".*.tmp"));
        QuotationSearchReportPdf.Write(path, report, true);
        using var zip = ZipFile.OpenRead(path);
        var returned = new List<int>();
        var sizes = new List<int>();
        foreach (var file in zip.Entries)
        {
            Assert.Equal($"Pesquisas-analitico-volume-{sizes.Count + 1:D4}.pdf", file.FullName);
            using var stream = file.Open();
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            using var pdf = PdfDocument.Open(bytes.ToArray());
            var text = string.Concat(pdf.GetPages().Select(p => p.Text));
            Assert.Contains("ensaio de volumes", text);
            Assert.Contains("28/11/2026", text);
            var rows = Regex.Matches(text, @"LinhaEnsaio(\d{5})").Select(m => int.Parse(m.Groups[1].Value)).ToArray();
            sizes.Add(rows.Length);
            returned.AddRange(rows);
        }
        Assert.Equal(new[] { 2048, 2048, 404 }, sizes);
        Assert.Equal(ordered, returned);
    }

    [Fact]
    public async Task MissingCacheSignalIsOnlyProducedForAnObservedItemSearch()
    {
        await using var db = await TestDatabase.CreateAsync();
        var contract = Contract(1);
        await db.Repository.UpsertContractsAsync([contract]);
        var client = new CountingClient();
        await using var search = new ItemSearchSessionService(client, db.Repository, Path.Combine(db.Directory, "work.db"));
        var prompt = new ContractItemPrompt(Guid.NewGuid(), PromptMatchLevel.Restrictive, "agulha");
        var normal = await search.EvaluateContractAsync(contract, [prompt], default, localOnly: true);
        var observed = await search.EvaluateContractAsync(contract, [prompt], default, localOnly: true, observeLocalCoverage: true);
        Assert.False(normal.IncompleteLocalCache);
        Assert.True(observed.IncompleteLocalCache);
        Assert.Equal(normal.MatchedItems, observed.MatchedItems);
        Assert.Equal(0, client.ItemListCalls + client.ResultCalls);
    }

    [Fact]
    public async Task ArchivedCriteriaRemainOrderedAndContinuationPreservesTheOriginalSlot()
    {
        var journal = new QuotationSearchJournal();
        var project = Guid.NewGuid();
        var first = Workspace(Guid.NewGuid(), ItemSearchPromptSlot.Restrictive, "linha inicial") with
            { GeoFilter = SearchGeoFilter.State("SP") };
        var partial = first with { Checkpoint = new() { ContractsExamined = 7 } };
        Assert.True(journal.Start(project, "Retomada sintética"));
        var observe = QuotationItemObservation.Begin(journal, project, "Ensaios", "Primeiro", first, true)!;
        observe.Bind(first);
        observe.Finish(partial);
        var day = new DateOnly(2026, 11, 28);
        for (var i = 1; i <= 1050; i++)
        {
            var query = new SearchQuery($"busca{i}", SearchGeoFilter.All, day, day);
            var run = journal.BeginMain(project, Guid.NewGuid(), "Outro", query, SearchText.ParseMainCriteria(query.Text), true)!;
            run.BeginPage(0, query, null, null, 50)!.End(true);
            run.Close("Início da busca seguinte.");
        }
        var item = await journal.LatestAsync(project, first.LineId);
        Assert.NotNull(item);
        Assert.Equal("SP", Assert.Single(item.Snapshot().AllEntries()).Filter.Geography.Uf);
        var restore = QuotationItemObservation.PrepareResume(journal, project, partial);
        Assert.NotNull(restore);
        await restore;
        observe = QuotationItemObservation.Begin(journal, project, "Ensaios", "Primeiro", partial, false)!;
        observe.Bind(partial);
        observe.Finish(partial with { Checkpoint = partial.Checkpoint with { CandidateSetExhausted = true } });
        var report = journal.Snapshot(journal.Stop(project)!);
        Assert.Equal(1051, report.CriterionCount);
        Assert.Contains("1051 item(ns) pesquisado(s)", QuotationSearchReportPdf.Preview(report, false));
        var entries = report.AllEntries().ToArray();
        Assert.Equal(2, entries[0].Actions);
        Assert.Equal("linha inicial", entries[0].Filter.Text);
        Assert.Equal(Enumerable.Range(1, 1050).Select(i => $"busca{i}"), entries.Skip(1).Select(e => e.Filter.Text));
        Assert.All(entries, e => Assert.True(e.LocalZero));
    }
}
