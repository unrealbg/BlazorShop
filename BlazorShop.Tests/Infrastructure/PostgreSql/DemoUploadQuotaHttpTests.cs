namespace BlazorShop.Tests.Infrastructure.PostgreSql;

using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;

using BlazorShop.Application.DTOs;
using BlazorShop.Infrastructure.Demo;

using Microsoft.Extensions.DependencyInjection;

using Xunit;

using static RefreshEligibilityHttpTests;

/// <summary>The 25 MiB image quota of one demo workspace, through the real middleware, session manager and controller.</summary>
[Collection(PostgreSqlCollection.Name)]
public sealed class DemoUploadQuotaHttpTests(PostgreSqlFixture database)
{
    private const int FiveMebibytes = 5 * 1024 * 1024;

    [Fact]
    public async Task ParallelUploads_StopAtTheQuotaOfTheirOwnSession_AndNeverLimitAStoreAdmin()
    {
        await using var api = await IdentityHttpHost.CreateAsync(database.ConnectionString, demoEnabled: true);
        var (credential, session) = await StartDemoAdminAsync(api);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => UploadAsync(api, session, credential, FiveMebibytes)));

        Assert.Equal(5, results.Count(result => result.Status == HttpStatusCode.OK));
        Assert.All(results.Where(result => result.Status != HttpStatusCode.OK), AssertOverQuota);
        AssertOverQuota(await UploadAsync(api, session, credential, 8));
        Assert.Equal(25L * 1024 * 1024, StoredBytes(results));

        var (otherCredential, otherSession) = await StartDemoAdminAsync(api);
        Assert.Equal(HttpStatusCode.OK, (await UploadAsync(api, otherSession, otherCredential, FiveMebibytes)).Status);

        var admin = await api.LoginAsync(await api.CreateUserAsync("Admin"));
        var stored = new List<Upload>();
        try
        {
            for (var upload = 0; upload < 6; upload++) stored.Add(await UploadAsync(api, admin, credential: null, FiveMebibytes));
            Assert.All(stored, result => Assert.Equal(HttpStatusCode.OK, result.Status));
        }
        finally
        {
            foreach (var result in stored.Where(result => result.Body?.Url is not null)) File.Delete(PathOf(result));
        }

        // Ending the workspaces removes their files.
        var sessions = api.Services.GetRequiredService<IDemoSessionManager>();
        await sessions.EndAsync(credential);
        await sessions.EndAsync(otherCredential);
        Assert.Equal(0, StoredBytes(results));
    }

    [Fact]
    public async Task Reservations_AreAtomic_AndUnknownSessionsGetNone()
    {
        await using var api = await IdentityHttpHost.CreateAsync(database.ConnectionString, demoEnabled: true);
        var (credential, _) = await StartDemoAdminAsync(api);
        var sessions = api.Services.GetRequiredService<IDemoSessionManager>();
        string id;
        await using (var lease = await sessions.AcquireAsync(credential)) id = lease!.Context.Id;

        var granted = 0;
        Parallel.For(0, 400, new ParallelOptions { MaxDegreeOfParallelism = 16 }, _ =>
        {
            if (sessions.TryReserveUpload(id, 1024 * 1024)) Interlocked.Increment(ref granted);
        });

        Assert.Equal(25, granted);
        Assert.False(sessions.TryReserveUpload(id, 1));
        Assert.False(sessions.TryReserveUpload(id, -1));
        Assert.False(sessions.TryReserveUpload("unknown", 1));
        await sessions.EndAsync(credential);
        Assert.False(sessions.TryReserveUpload(id, 1));
    }

    private static async Task<(string Credential, Session Session)> StartDemoAdminAsync(IdentityHttpHost api)
    {
        var (credential, user) = await SessionObservationHttpTests.StartDemoAsync(api, "Admin");
        return (credential, await api.LoginAsync(user, credential));
    }

    private static async Task<Upload> UploadAsync(IdentityHttpHost api, Session session, string? credential, int size)
    {
        var bytes = new byte[size];
        new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(bytes, 0);
        var image = new ByteArrayContent(bytes);
        image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        using var form = new MultipartFormDataContent { { image, "file", "demo.png" } };
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/upload/image") { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);
        if (credential is not null) request.Headers.Add("X-BlazorShop-Demo-Session", credential);
        using var response = await api.SendRawAsync(request);
        return new Upload(response.StatusCode, await response.Content.ReadFromJsonAsync<FileUploadResponse>());
    }

    private static void AssertOverQuota(Upload upload)
    {
        Assert.Equal(HttpStatusCode.BadRequest, upload.Status);
        Assert.Equal("This demo workspace has reached its image upload limit.", upload.Body!.Message);
    }

    private static long StoredBytes(IEnumerable<Upload> uploads) =>
        uploads.Where(upload => upload.Status == HttpStatusCode.OK).Select(PathOf).Where(File.Exists).Sum(path => new FileInfo(path).Length);

    // The content root of IdentityHttpHost is the test output folder.
    private static string PathOf(Upload upload) =>
        Path.Combine(AppContext.BaseDirectory, "uploads", upload.Body!.Url.Split("/uploads/")[1]);

    private sealed record Upload(HttpStatusCode Status, FileUploadResponse? Body);
}
