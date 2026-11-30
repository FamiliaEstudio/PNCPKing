using PNCPKing.Core.Interfaces;
using PNCPKing.Core.Models;
using PNCPKing.Core.Quotations;
using PNCPKing.Core.Search;

namespace PNCPKing.Infrastructure.Services;

// Reads exactly the page requested by the search. The ordinary route forwards the original progress sink.
public static class MainSearchReportPage
{
    public static Task<PriceCacheLocalPage> ReadAsync(IPriceCacheRepository repository, SearchQuery query,
        SearchExpression expression, decimal? minimum, decimal? maximum, PriceCacheLocalCursor? cursor, int size,
        IProgress<PriceCacheLocalProgress> progress, CancellationToken token, QuotationSearchJournal.MainRun? run,
        int part = 0)
    {
        QuotationSearchJournal.RecordedCriterion? entry = null;
        if (run != null)
        {
            try { entry = run.BeginPage(part, query, minimum, maximum, size); }
            catch (Exception) { /* A report must never interrupt the search. */ }
        }
        if (entry == null)
            return repository.SearchLocalAfterAsync(query, expression, minimum, maximum, cursor, size,
                PriceCacheLocalReadOrder.Discovery, progress, token);
        return ReadObservedAsync(repository, query, expression, minimum, maximum, cursor, size, progress, token, entry);
    }

    private static async Task<PriceCacheLocalPage> ReadObservedAsync(IPriceCacheRepository repository,
        SearchQuery query, SearchExpression expression, decimal? minimum, decimal? maximum,
        PriceCacheLocalCursor? cursor, int size, IProgress<PriceCacheLocalProgress> progress,
        CancellationToken token, QuotationSearchJournal.RecordedCriterion entry)
    {
        var observer = new PageProgress(entry, progress, token);
        try
        {
            var page = await repository.SearchLocalAfterAsync(query, expression, minimum, maximum, cursor, size,
                PriceCacheLocalReadOrder.Discovery, observer, token).ConfigureAwait(false);
            observer.Complete(page);
            if (entry.PendingArchive is { } pending) await pending.ConfigureAwait(false);
            return page;
        }
        catch (Exception error)
        {
            entry.Partial(error switch
            {
                OperationCanceledException => "Leitura interrompida.",
                TimeoutException => "Tempo de leitura esgotado.",
                _ => "Falha na leitura da página local."
            });
            throw;
        }
    }

    private sealed class PageProgress(QuotationSearchJournal.RecordedCriterion entry,
        IProgress<PriceCacheLocalProgress> downstream, CancellationToken token) : IProgress<PriceCacheLocalProgress>
    {
        private int _delivered;
        public void Report(PriceCacheLocalProgress value)
        {
            try
            {
                if (!token.IsCancellationRequested && value.Rows.Count > 0)
                {
                    _delivered += value.Rows.Count;
                    entry.Rows(value.Rows);
                }
            }
            catch (Exception) { entry.Partial("Parte do retorno não pôde ser documentada."); }
            downstream.Report(value);
        }

        public void Complete(PriceCacheLocalPage page)
        {
            try
            {
                if (token.IsCancellationRequested) { entry.Partial("Leitura interrompida."); return; }
                // Discovery streams exactly a prefix of the result, before the grid removes duplicates.
                if (page.Rows is { } rows && rows.Count > _delivered) entry.Rows(rows, skip: _delivered);
                if (_delivered > (page.Rows?.Count ?? 0) || page.Rows == null && page.Hits.Count > 0)
                    entry.Partial("A página não confirmou todos os detalhes do retorno.");
                entry.End(!page.HasMore);
            }
            catch (Exception) { entry.Partial("Não foi possível confirmar o término da página."); }
        }
    }
}
