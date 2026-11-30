#if REPORTS
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Data.Sqlite;
using PNCPKing.App.ViewModels;
using PNCPKing.Core.Interfaces;
using PNCPKing.Core.Models;
using PNCPKing.Core.Quotations;
using PNCPKing.Infrastructure.Services;

internal static class SearchReportFaults
{
    private sealed class Fault(Exception failure) : IQuotationItemSearchService
    {
        public int Loads, Runs;
        public Task<QuotationItemSearchState> LoadAsync(QuotationItemSearchWorkspace w,CancellationToken token=default)
        {
            Loads++;
            return Task.FromResult(new QuotationItemSearchState(w,[]));
        }
        public Task<ItemSearchLocalSummary> GetLocalSummaryAsync(QuotationItemSearchWorkspace w,CancellationToken token=default)
            => throw new InvalidOperationException("Unexpected summary");
        public Task<ItemSearchLocalSummary> GetDeferredLocalSummaryAsync(QuotationItemSearchWorkspace w,CancellationToken token=default)
            => throw new InvalidOperationException("Unexpected summary");
        public Task SavePreferencesAsync(QuotationItemSearchWorkspace w,CancellationToken token=default) => Task.CompletedTask;
        public Task<QuotationItemSearchState> RunAsync(QuotationItemSearchWorkspace w,bool restart,
            IProgress<QuotationItemSearchProgress>? progress=null,IProgress<IReadOnlyList<ItemSearchRow>>? rowProgress=null,
            CancellationToken cancellationToken=default,QuotationItemObservation? observation=null)
        {
            Runs++;
            observation!.Bind(w);
            throw failure;
        }
    }

    public static async Task Run(string dir)
    {
        var main=(MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        var project=new QuotationProject(Guid.NewGuid(),"Falhas sintéticas",DateTimeOffset.Now,DateTimeOffset.Now);
        var display=new QuotationProjectDisplay(project);
        typeof(MainViewModel).GetField("_selectedQuotationProject",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(main,display);
        var journal=(QuotationSearchJournal)typeof(MainViewModel).GetProperty("SearchJournal",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(main)!;
        journal.Start(project.Id,project.Name);
        foreach(var failure in new Exception[]{new OperationCanceledException(),new TimeoutException(),new SqliteException("SQLite sintético",10),new IOException("I/O sintético")})
        {
            var id=Guid.NewGuid();
            var fake=new Fault(failure);
            await using var vm=new QuotationItemViewModel(main,null!,fake,null!,null!,null!,null!,null!,dir,project.Id,id);
            var line=new QuotationLine {Id=id,ProjectId=project.Id,Description="Item fictício",RequestedUnit="un",RequestedQuantity=1};
            typeof(QuotationItemViewModel).GetField("_line",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(vm,
                new QuotationLineDisplay(new QuotationLineAnalysis(line,[],[],0,0,0,0,0)));
            vm.SearchText="SKU sintético";
            Exception? seen=null;
            try {await vm.RunSearchAsync(true);} catch(Exception e){seen=e;}
            var entry=journal.Latest(project.Id,id)!.Snapshot().Entries.Single();
            if(entry.LocalZero || !entry.Partial || fake.Runs!=1 || fake.Loads!=(failure is OperationCanceledException?1:0) ||
               (failure is OperationCanceledException ? seen!=null : !ReferenceEquals(seen,failure)))
                throw new InvalidDataException("Falha ao preservar o comportamento da pesquisa.");
            Console.WriteLine($"{failure.GetType().Name}: incompleta, busca={fake.Runs}, recarga preexistente={fake.Loads}.");
        }
        var frozen=journal.Stop(project.Id)!;
        var count=journal.Snapshot(frozen).Entries.Length;
        try
        {
            QuotationSearchReportPdf.Write(Path.Combine(dir,Guid.NewGuid().ToString(),"bloqueado.pdf"),journal.Snapshot(frozen),true);
            throw new InvalidDataException("Era esperada falha de gravação do relatório.");
        }
        catch(DirectoryNotFoundException){}
        if(count!=4 || journal.Snapshot(frozen).Entries.Length!=count || !journal.Start(project.Id,project.Name))
            throw new InvalidDataException("Falha de exportação prejudicou o próximo período.");
        Console.WriteLine("Falha de gravação: período congelado reaberto; próximo acompanhamento disponível.");
    }
}
#endif
