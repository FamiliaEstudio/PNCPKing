using ClosedXML.Excel;
using PNCPKing.Core.Models;
using PNCPKing.Core.Quotations;
using PNCPKing.Core.Search;
using PNCPKing.Infrastructure.Data;
using PNCPKing.Infrastructure.Services;
using UglyToad.PdfPig;

namespace PNCPKing.Tests;

public sealed partial class QuotationItemSearchTests
{
    [Fact]
    public async Task ReportPreservesOrderImportedConjunctionAndIndependentItemOutcomes()
    {
        await using var db = await TestDatabase.CreateAsync();
        var repo = new SqliteQuotationRepository(db.Repository.DatabasePath);
        var project = await repo.CreateProjectAsync("Cotação fictícia Alfa");
        var book = Path.Combine(db.Directory, "entrada.xlsx");
        using (var workbook = new XLWorkbook())
        {
            var ws = workbook.Worksheets.Add("Itens");
            ws.Cell(1,1).Value="agulha + bordado C:(laboratorio)"; ws.Cell(1,2).Value="SKU fictício A";
            ws.Cell(1,3).Value=1; ws.Cell(1,4).Value="un"; ws.Cell(1,7).Value=1;
            workbook.SaveAs(book);
        }
        var imported = await new QuotationWorkbookImportService().ReadAsync(book);
        await repo.CreateAutomationRunAsync(project.Id, Path.Combine(db.Directory,"saida.xlsx"),"Ensaio",
            SearchGeoFilter.All, DateOnly.FromDateTime(DateTime.Today.AddDays(-20)),DateOnly.FromDateTime(DateTime.Today),
            imported.Items,AdequacyWeights.Default);
        var first = Assert.Single(await repo.GetLinesAsync(project.Id));
        var second = Guid.NewGuid();
        await repo.SaveSampleAsync(project.Id,second,new QuotationLineInput("SKU fictício B",1,"un",null,null),[]);
        var c = Contract(1) with { Object="laboratorio", PublicationDate=DateTimeOffset.Now.AddDays(-2) };
        var missing = Contract(2) with { Object="reserva", Uf="MG", PublicationDate=c.PublicationDate };
        var stale = Contract(3) with { Object="pendente", Uf="RJ", PublicationDate=c.PublicationDate };
        await db.Repository.UpsertContractsAsync([c,missing,stale]);
        await db.Repository.UpsertItemsAsync(c.PncpId,[SearchItem(c.PncpId)],false);
        await db.Repository.ReplaceItemResultsAsync(c.PncpId,1,[SearchResult(c) with {
            ResultDate=DateOnly.FromDateTime(DateTime.Today.AddDays(-2)), HomologatedUnitValueScaled=DecimalScale.ToScaled(12.3456m) }]);
        await db.Repository.UpsertItemsAsync(stale.PncpId,[SearchItem(stale.PncpId)],false);
        var client=new CountingClient();
        await using var search=new ItemSearchSessionService(client,db.Repository,Path.Combine(db.Directory,"work.db"));
        var service=new QuotationItemSearchService(db.Repository,repo,search);
        var journal=new QuotationSearchJournal();
        Assert.True(journal.Start(project.Id,project.Name));
        var prompts = new ItemSearchPromptSet { LineId=first.Id,RestrictiveText=first.SearchText,IntermediateText="agulha + esteril C:(laboratorio)",BroadText="agulha veterinaria" };
        async Task Run(Guid item, string label, ItemSearchPromptSlot slot,string text)
        {
            var uf = item == first.Id ? "SP" : text.Contains("reserva") ? "MG" : "RJ";
            var w=Workspace(item,slot,text) with { BatchCount=1, GeoFilter=SearchGeoFilter.State(uf) };
            var observer=QuotationItemObservation.Begin(journal,project.Id,project.Name,label,w,true,item==first.Id?prompts:null)!;
            var found=await service.RunAsync(w,true,observation:observer);
            observer.Finish(found.Workspace);
        }
        Assert.Single(SearchText.ParseMainCriteria(SearchText.ToMainCriteria(first.SearchText)));
        Assert.Equal(2,SearchText.ParseMainCriteria("agulha + bordado").Count);
        await Run(first.Id,first.EffectiveDisplayName,ItemSearchPromptSlot.Restrictive,first.SearchText);
        await Run(first.Id,first.EffectiveDisplayName,ItemSearchPromptSlot.Intermediate,prompts.IntermediateText);
        await Run(second,"SKU fictício B",ItemSearchPromptSlot.Custom,"agulha C:(reserva)");
        await Run(second,"SKU fictício B",ItemSearchPromptSlot.Custom,"agulha C:(pendente)");
        var period=journal.Stop(project.Id)!;
        var report=journal.Snapshot(period);
        Assert.Equal(new[]{first.Id,first.Id,second,second},report.Entries.Select(e=>e.ItemId));
        Assert.Equal(new[]{first.SearchText,prompts.IntermediateText,"agulha C:(reserva)","agulha C:(pendente)"},report.Entries.Select(e=>e.Filter.Text));
        Assert.Equal((1,false),(report.Entries[0].Count,report.Entries[0].Partial));
        Assert.True(report.Entries[1].LocalZero);
        Assert.All(report.Entries.Skip(2),e=>{Assert.True(e.Partial);Assert.False(e.LocalZero);});
        Assert.Equal(0,client.ItemListCalls+client.ResultCalls);
        var dir=Environment.GetEnvironmentVariable("PNCPKING_REPORT_EXAMPLES") ?? db.Directory;
        Directory.CreateDirectory(dir);
        foreach (var analytic in new[]{false,true})
        {
            var path=Path.Combine(dir,analytic?"exemplo-analitico.pdf":"exemplo-sintetico.pdf");
            QuotationSearchReportPdf.Write(path,report,analytic);
            using var pdf=PdfDocument.Open(path);
            var text=string.Concat(pdf.GetPages().Select(page=>page.Text));
            Assert.Contains("Cotação fictícia Alfa",text);
            Assert.Contains(first.SearchText,text); Assert.Contains("Retorno zero",text);
            if (analytic)
            {
                Assert.Contains("12,3456",text);Assert.Contains("agulha veterinaria",text);
                Assert.Contains("sem execução observada",text);Assert.Contains("Agulha para bordado",text);
                Assert.Contains("cache local ausente",text);
            }
        }
    }

    [Fact]
    public async Task ReportContinuationExcludesStoredRowsAndSeparatesChangedRange()
    {
        await using var db=await TestDatabase.CreateAsync();
        var repo=new SqliteQuotationRepository(db.Repository.DatabasePath);
        var project=await repo.CreateProjectAsync("Paginação fictícia");
        var id=Guid.NewGuid(); await repo.SaveSampleAsync(project.Id,id,new QuotationLineInput("Agulha",1,"un",null,null),[]);
        var contracts=Enumerable.Range(1,53).Select(n=>Contract(n) with {PublicationDate=DateTimeOffset.Now.AddDays(-2)}).ToArray();
        await db.Repository.UpsertContractsAsync(contracts);
        foreach(var c in contracts)
        {
            await db.Repository.UpsertItemsAsync(c.PncpId,[SearchItem(c.PncpId)],false);
            await db.Repository.ReplaceItemResultsAsync(c.PncpId,1,[SearchResult(c)]);
        }
        await using var sessions=new ItemSearchSessionService(new CountingClient(),db.Repository,Path.Combine(db.Directory,"work.db"));
        var service=new QuotationItemSearchService(db.Repository,repo,sessions);
        var w=Workspace(id,ItemSearchPromptSlot.Restrictive,"agulha") with {BatchCount=1};
        var saved=await service.RunAsync(w,true);
        Assert.Equal(50,saved.Rows.Count);
        var journal=new QuotationSearchJournal(); journal.Start(project.Id,project.Name);
        var restored=await service.LoadAsync(w);
        Assert.Null(journal.Latest(project.Id,id));
        var tap=QuotationItemObservation.Begin(journal,project.Id,project.Name,"Agulha",restored.Workspace,false)!;
        var more=await service.RunAsync(restored.Workspace,false,observation:tap); tap.Finish(more.Workspace);
        Assert.Equal(53,more.Rows.Count);
        var newRows=Assert.Single(journal.Latest(project.Id,id)!.Snapshot().Entries);
        Assert.Equal(3,newRows.Count); Assert.True(newRows.Partial);
        tap=QuotationItemObservation.Begin(journal,project.Id,project.Name,"Agulha",w,true)!;
        var page=await service.RunAsync(w,true,observation:tap); tap.Finish(page.Workspace);
        Assert.False(page.Workspace.Checkpoint.CandidateSetExhausted);
        Assert.True(journal.Latest(project.Id,id)!.Snapshot().Entries.Single().Partial);
        var interleaved=w with {Slot=ItemSearchPromptSlot.Intermediate,SearchText="semocorrenciasintetica"};
        var middle=QuotationItemObservation.Begin(journal,project.Id,project.Name,"Agulha",interleaved,true)!;
        var empty=await service.RunAsync(interleaved,true,observation:middle); middle.Finish(empty.Workspace);
        tap=QuotationItemObservation.Begin(journal,project.Id,project.Name,"Agulha",page.Workspace,false)!;
        more=await service.RunAsync(page.Workspace,false,observation:tap); tap.Finish(more.Workspace);
        var altered=more.Workspace with {MinimumUnitPrice=999m};
        tap=QuotationItemObservation.Begin(journal,project.Id,project.Name,"Agulha",altered,false)!;
        var closed=await service.RunAsync(altered,false,observation:tap); tap.Finish(closed.Workspace);
        var entries=journal.Snapshot(journal.Stop(project.Id)!).Entries;
        Assert.Equal(new[]{3,53,0,0},entries.Select(e=>e.Count));
        Assert.False(entries[1].Partial); Assert.Equal(2,entries[1].Actions);
        Assert.True(entries[2].LocalZero); Assert.True(entries[3].Partial); Assert.False(entries[3].LocalZero);
    }

    [Fact]
    public void ReportCutFailuresAndLimitsCannotBecomeAnEmptyCompletedSearch()
    {
        var j=new QuotationSearchJournal(); var project=Guid.NewGuid(); var id=Guid.NewGuid();
        var w=Workspace(id,ItemSearchPromptSlot.Restrictive,"agulha"); j.Start(project,"Ensaio");
        var tap=QuotationItemObservation.Begin(j,project,"Ensaio","Item",w,true)!; tap.Bind(w);
        var c=Contract(1); var row=new ItemSearchRow(c,SearchItem(c.PncpId),SearchResult(c),ItemSearchPriceState.Homologated,"",false);
        tap.Deliver(Enumerable.Repeat(row,175).ToArray(),false);
        var p=j.Stop(project)!; tap.Deliver([row],false);
        tap.Finish(w with {Checkpoint=new(){CandidateSetExhausted=true}});
        var frozen=j.Snapshot(p).Entries.Single(); Assert.Equal(175,frozen.Count); Assert.Equal(128,frozen.Results.Length);
        Assert.True(frozen.Partial); Assert.False(frozen.Exhausted);
        j.Start(project,"Ensaio");
        var failed=QuotationItemObservation.Begin(j,project,"Ensaio","Item",w,true)!; failed.Bind(w); failed.Fail();
        var uncertain=QuotationItemObservation.Begin(j,project,"Ensaio","Item",w,true)!; uncertain.Bind(w); uncertain.UncertainPage();
        uncertain.Finish(w with {Checkpoint=new(){CandidateSetExhausted=true}});
        j.Leave(project);
        Assert.All(j.Snapshot(j.Periods(project).Last()).Entries,e=>Assert.False(e.LocalZero));
    }
}
