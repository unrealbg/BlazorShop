namespace BlazorShop.Infrastructure.Demo
{
    public interface IDemoSessionManager
    {
        bool IsEnabled { get; }

        Task<DemoSessionStartResult> CreateAsync(CancellationToken cancellationToken = default);

        ValueTask<DemoSessionLease?> AcquireAsync(string token, CancellationToken cancellationToken = default, bool readOnly = false);

        Task EndAsync(string token, CancellationToken cancellationToken = default);

        Task CleanupExpiredAsync(CancellationToken cancellationToken = default);

        /// <summary>Atomically counts an upload against the session quota; false when it does not fit or the session is unknown.</summary>
        bool TryReserveUpload(string sessionId, long bytes);

        void RegisterUploadedFile(string sessionId, string filePath);
    }

    public sealed record DemoSessionStartResult(
        string Token,
        DateTime ExpiresAtUtc);
}
