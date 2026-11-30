using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows.Threading;
using PNCPKing.App.Services;
using PNCPKing.App.ViewModels;
using PNCPKing.Core.Models;
using PNCPKing.Core.Quotations;
using PNCPKing.Core.Search;
using PNCPKing.Infrastructure.Data;
using PNCPKing.Infrastructure.Services;

internal static partial class Program
{
    // Same WPF page methods as the main window, with isolated SQLite, no startup services or external profile.
    private static async Task MeasureMainPrices(string dir, string path, string mode, int round)
    {
        var fixture = JsonSerializer.Deserialize<Fixture>(await File.ReadAllTextAsync(Path.Combine(dir, "synthetic-fixture.json")))!;
        var factory = new SqliteConnectionFactory(path, resourceProfile: ResourceUsageProfile.Restricted);
        var repo = new SqlitePriceCacheRepository(factory);
        var vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
        void Set(string key, object? value) => typeof(MainViewModel).GetField(key, flags)!.SetValue(vm, value);
        object? Call(string method, params object?[] args) => typeof(MainViewModel).GetMethod(method, flags)!.Invoke(vm, args);
        var rows = new RangeObservableCollection<ItemSearchDisplayRow>();
        Set("<ItemSearchRows>k__BackingField", rows);
        Set("<ContractResults>k__BackingField", new RangeObservableCollection<ContractRecord>());
        Set("_performanceTelemetry", new AppPerformanceTelemetry());
        foreach (var field in new[] { "_localPendingApplyKeys", "_visibleItemKeys", "_currentItemResultKeys" })
            Set(field, new HashSet<string>());
        Set("_retainedItemRows", new Dictionary<string, ItemSearchDisplayRow>());
        Set("_loadingContractResultsGeneration", -1);
        var bufferType = typeof(MainViewModel).Assembly.GetType("PNCPKing.App.ViewModels.UiBatchBuffer`1")!.MakeGenericType(typeof(ItemSearchDisplayRow));
        using var buffer = (IDisposable)Activator.CreateInstance(bufferType, new Action<IReadOnlyList<ItemSearchDisplayRow>>(batch =>
        {
            foreach (var row in batch) rows.Add(row);
        }))!;
        Set("_itemResultBuffer", buffer);
        Set("_priceCacheRepository", repo);
#if REPORTS
        QuotationSearchJournal? journal = null;
        if (mode != "off")
        {
            Set("_selectedQuotationProject", new QuotationProjectDisplay(fixture.Project));
            journal = (QuotationSearchJournal)typeof(MainViewModel).GetProperty("SearchJournal", flags)!.GetValue(vm)!;
            journal.Start(fixture.Project.Id, fixture.Project.Name);
            Call("TrackingChanged");
        }
#endif
        var count = int.TryParse(Environment.GetEnvironmentVariable("PNCPKING_REPORT_BENCH_ITEMS"), out var size)
            ? Math.Clamp(size, 4, Size) : Size;
        var latencies = new List<double>(count);
        var delays = new List<double>();
        var tick = Stopwatch.StartNew();
        var pulse = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
        pulse.Tick += (_,_) => { delays.Add(Math.Max(0, tick.Elapsed.TotalMilliseconds - 16)); tick.Restart(); };
        using var process = Process.GetCurrentProcess();
        long peak = process.WorkingSet64, privatePeak = process.PrivateMemorySize64;
        var startSql = Measurements.Sql(); var startVfs = SqliteFileIo.Values(); var startIo = Measurements.ProcessIo(process);
        var allocated = GC.GetTotalAllocatedBytes();
        var watch = Stopwatch.StartNew();
        var visible = 0;
        var today = DateOnly.FromDateTime(DateTime.Today);
        pulse.Start();
        for (var i = 0; i < count; i++)
        {
            var start = Stopwatch.GetTimestamp();
            var text = (i % 3) switch { 0 => "semskuensaio", 1 => "componente", _ => "semskuensaio + componente + componente" };
            var parts = SearchText.ParseMainCriteria(text);
            var query = new SearchQuery(parts[0].OriginalText, SearchGeoFilter.All, today.AddDays(-10), today);
            var sequence = parts.Count > 1 ? new MainSearchLocalSequence(repo, query, parts) : null;
            Set("_localSearchSequence", sequence); Set("_activeSearchQuery", query);
            Set("_activeItemSearchExpression", parts[0]); Set("_activeCompoundPart", 0); Set("_queryText", text);
            Set("_localPriceCursor", null); Set("_localPricePage", 0); Set("_localPriceRowsLoaded", 0);
            Set("_localPricesNeedRefresh", false); Call("ResetCurrentItemRows");
#if REPORTS
            if (journal != null)
            {
                Call("CloseMainSearchReport", "Outra busca iniciou.");
                var line = new QuotationLine { Id = fixture.Items[i], ProjectId = fixture.Project.Id,
                    Description = $"Item de ensaio {i + 1}", RequestedQuantity = 1, RequestedUnit = "un" };
                vm.SearchReportTarget = new QuotationLineDisplay(new QuotationLineAnalysis(line, [], [], 0, 0, 0, 0, 0));
                Call("BeginMainSearchReport", query, parts);
            }
#endif
            do
            {
                await (Task<int>)Call("LoadLocalPricePageAsync", CancellationToken.None, null, null, 50, 0, null)!;
            } while (sequence?.HasMore == true);
            visible += rows.Count;
            latencies.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (i % 10 == 0) { process.Refresh(); peak = Math.Max(peak, process.WorkingSet64); privatePeak = Math.Max(privatePeak, process.PrivateMemorySize64); }
        }
        var totalMs = watch.Elapsed.TotalMilliseconds;
        var searchAllocated = GC.GetTotalAllocatedBytes() - allocated;
        var searchSql = Measurements.Delta(Measurements.Sql(), startSql);
        var searchVfs = Measurements.Delta(SqliteFileIo.Values(), startVfs);
        var searchIo = Measurements.Delta(Measurements.ProcessIo(process), startIo);
        var searchPulse = P95(delays); var searchMax = delays.DefaultIfEmpty().Max();
        delays.Clear(); tick.Restart();
        var beforeExport = Measurements.Sql(); var exportVfs0 = SqliteFileIo.Values(); var exportIo0 = Measurements.ProcessIo(process);
        long pdfBytes = 0; double exportMs = 0; int documented = 0, criteria = 0;
#if REPORTS
        SearchReportFileIo snapshotBefore = default, snapshotAfter = default;
        if (journal != null)
        {
            var frozen = journal.Stop(fixture.Project.Id)!;
            var report = journal.Snapshot(frozen);
            snapshotBefore = report.TemporaryFileIo;
            if (mode == "export")
            {
                var started = Stopwatch.GetTimestamp();
                var ext = QuotationSearchReportPdf.NeedsVolumes(report, true) ? "zip" : "pdf";
                var output = Path.Combine(dir, $"analitico-principal-{round}.{ext}");
                await Task.Run(() => QuotationSearchReportPdf.Write(output, report, true));
                exportMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                pdfBytes = new FileInfo(output).Length;
            }
            snapshotAfter = report.TemporaryFileIo;
            documented = report.AllEntries().Sum(e => e.Count); criteria = report.CriterionCount;
            if (criteria != count + 2 * (count / 3) || documented <= visible)
                throw new InvalidDataException($"Critérios ou candidatos divergentes: {criteria}/{documented}/{visible}.");
        }
        else if (typeof(MainViewModel).GetField("_searchJournal",flags)!.GetValue(vm) != null || vm.MainReportItems != null)
            throw new InvalidDataException("Acompanhamento desmarcado iniciou a coleta.");
#endif
        pulse.Stop(); process.Refresh(); peak = Math.Max(peak, process.WorkingSet64); privatePeak = Math.Max(privatePeak, process.PrivateMemorySize64);
        var result = new { mode, round, items = count, databaseBytes = new FileInfo(path).Length, visible, documented, criteria,
#if REPORTS
            snapshotBefore, snapshotAfter,
#endif
            totalMs, searchP95ms = P95(latencies), latenciesMs = latencies, searchHeartbeatP95ms = searchPulse, searchHeartbeatMaxMs = searchMax,
            searchAllocated, peakWorkingSet = peak, peakPrivate = privatePeak, searchSql, searchVfs, searchIo,
            exportMs, pdfBytes, exportSql = Measurements.Delta(Measurements.Sql(), beforeExport),
            exportVfs = Measurements.Delta(SqliteFileIo.Values(), exportVfs0), exportIo = Measurements.Delta(Measurements.ProcessIo(process), exportIo0),
            exportHeartbeatP95ms = P95(delays), exportHeartbeatMaxMs = delays.DefaultIfEmpty().Max() };
        await File.WriteAllTextAsync(Path.Combine(dir, $"{mode}-{round}.json"), JsonSerializer.Serialize(result));
        Console.WriteLine($"Tela principal {mode} {round}: {count} itens, {visible} linhas, p95 {P95(latencies):F3} ms.");
    }
}
