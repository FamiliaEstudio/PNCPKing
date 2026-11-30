using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Data.Sqlite;
using PNCPKing.App.ViewModels;
using PNCPKing.Core.Models;
using PNCPKing.Core.Quotations;
using PNCPKing.Infrastructure.Data;
using PNCPKing.Infrastructure.Services;

internal static partial class Program
{
    private const int Size = 450;
    private static readonly DateTimeOffset Now = DateTimeOffset.Now;
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 2 || args[0] is not ("seed" or "baseline" or "off" or "on" or "export" or "faults"))
            return 2;
        var dir = Path.GetFullPath(args[1]);
        var path = Path.Combine(dir, "synthetic.db");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Startup += async (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(dir);
#if REPORTS
                if (args[0] == "faults") { await SearchReportFaults.Run(dir); app.Shutdown(0); return; }
#endif
                if (args[0] == "seed")
                {
                    if (File.Exists(path)) throw new IOException("O banco sintético de destino já existe.");
                    await Seed(dir, path);
                }
                else
                {
                    if (!File.Exists(Path.Combine(dir,"synthetic-fixture.json")) || !File.Exists(path))
                        throw new InvalidDataException("Use a cópia do cenário gerado por seed.");
                    Measurements.Install(path);
                    SqliteFileIo.Install();
                    for (var round = 0; round < 2; round++)
                    {
                        if (Environment.GetEnvironmentVariable("PNCPKING_MAIN_REPORT_BENCH") == "1")
                            await MeasureMainPrices(dir, path, args[0], round);
                        else await Measure(dir, path, args[0], round);
                    }
                }
                app.Shutdown(0);
            }
            catch (Exception e) { Console.Error.WriteLine(e); app.Shutdown(1); }
        };
        return app.Run();
    }

    private static string Code(int i) => "loteensaio" + (char)('a' + i / 26) + (char)('a' + i % 26);
    private static string Expression(int i) => (i % 4 == 1 ? "inexistente" : "componente + azul") + " C:(" + Code(i % 20) + ")";
    private static async Task Seed(string dir, string path)
    {
        var db = new SqliteContractRepository(path);
        await db.InitializeAsync();
        ContractRecord Contract(int i, string description) => new()
        {
            PncpId = $"ensaio-{i:D5}", Cnpj = "00000000000000", PurchaseYear = Now.Year, PurchaseSequence = i+1,
            Object = description, Organization = "Órgão fictício", Unit = "Unidade de ensaio", Municipality = "Cidade de ensaio",
            Uf = "SP", ModalityId = 6, ModalityName = "Pregão", Status = "Divulgada", PublicationDate = Now.AddDays(-3),
            GlobalUpdatedAt = Now.AddDays(-2)
        };
        for (var i = 0; i < 20; i++)
        {
            var c = Contract(i, Code(i));
            await db.UpsertContractsAsync([c]);
            if (i % 4 == 2) continue;
            await db.UpsertItemsAsync(c.PncpId, [new ProcurementItem { ContractId = c.PncpId, ItemNumber = 1,
                Description = "Componente azul SKU fictício " + i, Unit = "un", HasResult = true,
                RequestedQuantityScaled = DecimalScale.ToScaled(1), Status = "Ativo" }], false);
            if (i % 4 == 3) continue;
            await db.ReplaceItemResultsAsync(c.PncpId, 1, [new HomologationResult { ContractId = c.PncpId,
                ItemNumber = 1, ResultSequence = 1, SupplierName = "Fornecedor fictício", ResultStatusId = 1,
                HomologatedUnitValueScaled = DecimalScale.ToScaled(10m + i / 100m), ResultDate = DateOnly.FromDateTime(Now.LocalDateTime.AddDays(-2)) }]);
        }
        var padding = string.Concat(Enumerable.Repeat("Material de laboratório fictício sem correspondência no ensaio. ", 32));
        for (var start = 0; start < 12000; start += 500)
            await db.UpsertContractsAsync(Enumerable.Range(start+20,500).Select(i => Contract(i, padding + i)).ToArray());
        var repo = new SqliteQuotationRepository(path);
        var project = await repo.CreateProjectAsync("Cotação sintética de ensaio");
        var ids = new Guid[Size];
        for (var i = 0; i < Size; i++)
        {
            ids[i] = Guid.NewGuid();
            await repo.SaveSampleAsync(project.Id, ids[i], new QuotationLineInput("Item sintético " + (i+1), 1, "un", null, null), []);
        }
        SqliteConnection.ClearAllPools();
        await File.WriteAllTextAsync(Path.Combine(dir,"synthetic-fixture.json"), JsonSerializer.Serialize(new Fixture(project,ids)));
        Console.WriteLine($"SEED {Size} itens, 12020 contratações, {new FileInfo(path).Length} bytes");
    }

    private sealed record Fixture(QuotationProject Project, Guid[] Items);
    private static double P95(List<double> values) => values.Count == 0 ? 0 :
        values.Order().ElementAt((int)Math.Ceiling(values.Count*.95)-1);
    private static async Task Measure(string dir, string path, string mode, int round)
    {
        var fixture = JsonSerializer.Deserialize<Fixture>(await File.ReadAllTextAsync(Path.Combine(dir,"synthetic-fixture.json")))!;
        var factory = new SqliteConnectionFactory(path, resourceProfile: ResourceUsageProfile.Restricted);
        var contracts = new SqliteContractRepository(factory);
        var repo = new SqliteQuotationRepository(factory);
        var service = new QuotationService(repo, new QuotationAnalyzer());
        await using var search = new ItemSearchSessionService(null!, contracts, Path.Combine(dir, "search-session.db"));
        var itemSearch = new QuotationItemSearchService(contracts, repo, search);
        var main = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        typeof(MainViewModel).GetField("_selectedQuotationProject", BindingFlags.NonPublic | BindingFlags.Instance)!
            .SetValue(main, new QuotationProjectDisplay(fixture.Project));
#if REPORTS
        QuotationSearchJournal? journal = null;
        if (mode != "off")
        {
            journal = (QuotationSearchJournal)typeof(MainViewModel).GetProperty("SearchJournal", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(main)!;
            journal.Start(fixture.Project.Id, fixture.Project.Name);
        }
#endif
        var count = int.TryParse(Environment.GetEnvironmentVariable("PNCPKING_REPORT_BENCH_ITEMS"), out var limit) ? Math.Clamp(limit, 4, Size) : Size;
        var latencies = new List<double>(); var delays = new List<double>();
        var tick = Stopwatch.StartNew();
        var pulse = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(16) };
        pulse.Tick += (_,_) => { delays.Add(Math.Max(0, tick.Elapsed.TotalMilliseconds-16)); tick.Restart(); };
        using var process = Process.GetCurrentProcess();
        var startSql = Measurements.Sql(); var startVfs=SqliteFileIo.Values(); var startIo = Measurements.ProcessIo(process);
        var allocated = GC.GetTotalAllocatedBytes(); var startMem = process.WorkingSet64;
        long peak = startMem, privatePeak = process.PrivateMemorySize64;
        var watch = Stopwatch.StartNew(); var visible = 0;
        pulse.Start();
        for (var i=0; i<count; i++)
        {
            var id=fixture.Items[i];
            var line = new QuotationLine { Id = id, ProjectId = fixture.Project.Id, Description="Item sintético " + (i+1),
                SearchText = Expression(i), RequestedQuantity=1, RequestedUnit="un" };
            await using var item = new QuotationItemViewModel(main, service, itemSearch, null!, null!, null!, null!, null!, dir, fixture.Project.Id, id);
            typeof(QuotationItemViewModel).GetField("_line", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(item,
                new QuotationLineDisplay(new QuotationLineAnalysis(line, [], [],0,0,0,0,0)));
            item.SearchText = line.SearchText; item.BatchCount = 1;
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            item.PropertyChanged += (_, e) => { if (e.PropertyName == "SearchSummary" &&
                (item.SearchSummary.Contains("parcial(is)") || item.SearchSummary.Contains("não pôde"))) ready.TrySetResult(); };
            var started = Stopwatch.GetTimestamp();
            await item.RunSearchAsync(true);
            latencies.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
            visible += item.SearchRows.Count;
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await Dispatcher.Yield(DispatcherPriority.Background);
            if (i % 10 == 0) { process.Refresh(); peak=Math.Max(peak,process.WorkingSet64); privatePeak=Math.Max(privatePeak,process.PrivateMemorySize64); }
        }
        var ms = watch.Elapsed.TotalMilliseconds;
        var searchSql = Measurements.Delta(Measurements.Sql(), startSql);
        var searchVfs=Measurements.Delta(SqliteFileIo.Values(),startVfs);
        var searchIo = Measurements.Delta(Measurements.ProcessIo(process), startIo);
        var searchPulse = P95(delays); var searchMax = delays.DefaultIfEmpty().Max();
        var searchAllocated = GC.GetTotalAllocatedBytes()-allocated;
        delays.Clear(); tick.Restart();
        var beforeExport = Measurements.Sql(); var exportVfs0=SqliteFileIo.Values(); var exportIo0 = Measurements.ProcessIo(process);
        long pdfBytes=0; double exportMs=0; int documented=0, zeros=0, partial=0;
#if REPORTS
        if (journal != null)
        {
            var frozen = journal.Stop(fixture.Project.Id)!;
            if (mode == "export")
            {
                var started = Stopwatch.GetTimestamp();
                var report = journal.Snapshot(frozen);
                var ext = QuotationSearchReportPdf.NeedsVolumes(report, true) ? "zip" : "pdf";
                var output = Path.Combine(dir, $"analitico-{round}.{ext}");
                await Task.Run(() => QuotationSearchReportPdf.Write(output, report, true));
                exportMs=Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                pdfBytes=new FileInfo(output).Length;
            }
            var snapshot = journal.Snapshot(frozen);
            if (snapshot.CriterionCount != count) throw new InvalidDataException("Tentativas perdidas.");
            foreach (var entry in snapshot.AllEntries())
            {
                documented += entry.Count;
                if (entry.LocalZero) zeros++;
                if (entry.Partial) partial++;
            }
            if (documented!=visible || zeros==0 || partial==0) throw new InvalidDataException($"Resultado divergente: {documented}/{visible}, zeros {zeros}, parciais {partial}.");
        }
        else if (typeof(MainViewModel).GetField("_searchJournal", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(main) != null)
            throw new InvalidDataException("Abrir item com a caixa desmarcada criou um coletor antes de pedir o relatório.");
#endif
        pulse.Stop(); process.Refresh(); peak=Math.Max(peak,process.WorkingSet64); privatePeak=Math.Max(privatePeak,process.PrivateMemorySize64);
        var result = new { mode, round, items=count, databaseBytes=new FileInfo(path).Length, visible, documented, zeros, partial,
            latenciesMs=latencies, totalMs=ms, searchP95ms=P95(latencies), searchHeartbeatP95ms=searchPulse, searchHeartbeatMaxMs=searchMax,
            searchAllocated, initialWorkingSet=startMem, peakWorkingSet=peak, peakPrivate=privatePeak, searchSql, searchVfs, searchIo,
            exportMs, pdfBytes, exportSql=Measurements.Delta(Measurements.Sql(),beforeExport),
            exportVfs=Measurements.Delta(SqliteFileIo.Values(),exportVfs0), exportIo=Measurements.Delta(Measurements.ProcessIo(process),exportIo0), exportHeartbeatP95ms=P95(delays),
            exportHeartbeatMaxMs=delays.DefaultIfEmpty().Max(), heartbeatSamples=delays.Count };
        var json=JsonSerializer.Serialize(result);
        await File.WriteAllTextAsync(Path.Combine(dir,$"{mode}-{round}.json"),json);
        Console.WriteLine($"Abrir item {mode} {round}: {count} itens, {visible} linhas, p95 {P95(latencies):F3} ms.");
    }
}
