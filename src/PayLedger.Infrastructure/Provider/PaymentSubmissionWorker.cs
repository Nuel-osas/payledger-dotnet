using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PayLedger.Application.Payments.Submission;

namespace PayLedger.Infrastructure.Provider;

/// <summary>Runs <see cref="PaymentSubmissionProcessor"/> on a fixed interval, in a fresh DI scope per pass.</summary>
internal sealed partial class PaymentSubmissionWorker(
    IServiceScopeFactory scopes,
    IOptions<SubmissionOptions> options,
    TimeProvider clock,
    ILogger<PaymentSubmissionWorker> logger) : BackgroundService
{
    private readonly ILogger _logger = logger;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(options.Value.PollInterval, clock);
        try
        {
            do
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var processor = scope.ServiceProvider.GetRequiredService<PaymentSubmissionProcessor>();
                    var attempted = await processor.ProcessDueAsync(stoppingToken);
                    if (attempted > 0)
                    {
                        LogPass(attempted);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // One bad pass (database blip) must not kill the worker for the life of the process.
                    LogPassFailed(ex);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Submission pass attempted {Count} payments")]
    private partial void LogPass(int count);

    [LoggerMessage(Level = LogLevel.Error, Message = "Submission pass failed; the next pass will retry")]
    private partial void LogPassFailed(Exception exception);
}
