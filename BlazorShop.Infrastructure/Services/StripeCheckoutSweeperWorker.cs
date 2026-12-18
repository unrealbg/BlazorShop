namespace BlazorShop.Infrastructure.Services;

using BlazorShop.Application.Options;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

/// <summary>
/// Runs <see cref="IStripeCheckoutSweeper"/> every <see cref="StripeCheckoutSweeperOptions.PollSeconds"/>.
/// It runs outside any request, so no demo session is ever in scope.
/// </summary>
public sealed class StripeCheckoutSweeperWorker(IServiceScopeFactory scopes,
    IOptions<StripeCheckoutSweeperOptions> options, IOptions<StripeOptions> stripe,
    ILogger<StripeCheckoutSweeperWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled || !stripe.Value.Enabled) return;
        var interval = TimeSpan.FromSeconds(options.Value.PollSeconds);
        while (!stoppingToken.IsCancellationRequested)
        {
            // Wait first, so the first sweep does not compete with application startup.
            try { await Task.Delay(interval, stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<IStripeCheckoutSweeper>().SweepOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Stripe checkout sweep failed; it will run again after the poll interval.");
            }
        }
    }
}
