using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Asisya.Application.Common;
using Asisya.Application.Products.BulkGeneration;
using Asisya.Domain.Products;
using Asisya.IntegrationTests.Infrastructure;

namespace Asisya.IntegrationTests;

/// <summary>API side of asynchronous generation (no broker or worker involved: acceptance only needs PostgreSQL).</summary>
public sealed class BulkGenerationJobApiTests(ApiFactory factory)
{
    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Submitting_returns_202_with_location_and_stores_the_job_and_its_outbox_message()
    {
        var client = await factory.CreateAuthenticatedClientAsync();
        var category = await TestData.CreateCategoryAsync(client);

        var response = await BulkJobTestData.SubmitAsync(client, 100, [category.CategoryId], cancellationToken: _ct);

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        var job = await response.Content.ReadFromJsonAsync<BulkGenerationJobDto>(_ct);
        Assert.Equal(BulkGenerationJobStatus.Pending, job!.Status);
        Assert.Equal(100, job.RequestedCount);
        Assert.Equal(0, job.InsertedCount);
        Assert.Equal($"/Products/bulk-jobs/{job.JobId}", response.Headers.Location?.AbsolutePath);
        Assert.Contains("\"status\":\"Pending\"", await response.Content.ReadAsStringAsync(_ct), StringComparison.Ordinal);

        var fetched = await client.GetFromJsonAsync<BulkGenerationJobDto>(response.Headers.Location, _ct);
        Assert.Equal(job.JobId, fetched!.JobId);
        Assert.Equal([category.CategoryId], fetched.CategoryIds);

        Assert.Equal(1, await BulkJobTestData.ScalarAsync(factory,
            "SELECT count(*) FROM outbox_messages WHERE payload->>'jobId' = @jobId AND message_type = @type", _ct,
            ("jobId", job.JobId.ToString()), ("type", BulkGenerationRequestedMessage.Type)));
    }

    [Fact]
    public async Task Job_and_outbox_message_are_written_in_one_transaction()
    {
        var client = await BulkJobTestData.CreateClientForNewUserAsync(factory, _ct);
        var category = await TestData.CreateCategoryAsync(await factory.CreateAuthenticatedClientAsync());

        // Make the outbox insert fail inside the same SaveChanges as the job insert.
        await BulkJobTestData.ExecuteAsync(factory, """
            CREATE FUNCTION test_reject_outbox() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'outbox unavailable'; END $$;
            CREATE TRIGGER test_reject_outbox BEFORE INSERT ON outbox_messages FOR EACH ROW EXECUTE FUNCTION test_reject_outbox();
            """, _ct);
        try
        {
            var response = await BulkJobTestData.SubmitAsync(client, 10, [category.CategoryId], cancellationToken: _ct);

            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        }
        finally
        {
            await BulkJobTestData.ExecuteAsync(factory,
                "DROP TRIGGER test_reject_outbox ON outbox_messages; DROP FUNCTION test_reject_outbox();", _ct);
        }

        var jobs = await client.GetFromJsonAsync<PagedResult<BulkGenerationJobDto>>(BulkJobTestData.JobsPath, _ct);
        Assert.Equal(0, jobs!.TotalCount);
    }

    [Fact]
    public async Task Invalid_requests_are_rejected_with_validation_problems_and_store_nothing()
    {
        var client = await BulkJobTestData.CreateClientForNewUserAsync(factory, _ct);

        var unknownCategory = await BulkJobTestData.SubmitAsync(client, 10, [int.MaxValue], cancellationToken: _ct);
        var tooMany = await BulkJobTestData.SubmitAsync(client, 5_001, [1], cancellationToken: _ct);
        var badKey = await BulkJobTestData.SubmitAsync(client, 10, [1], idempotencyKey: "has space", cancellationToken: _ct);

        foreach (var (response, field) in new[] { (unknownCategory, "categoryIds"), (tooMany, "count"), (badKey, "idempotencyKey") })
        {
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>(_ct);
            Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _), field);
        }

        var jobs = await client.GetFromJsonAsync<PagedResult<BulkGenerationJobDto>>(BulkJobTestData.JobsPath, _ct);
        Assert.Equal(0, jobs!.TotalCount);
    }

    [Fact]
    public async Task Idempotency_keys_replay_one_job_per_user_and_conflict_if_the_payload_changes()
    {
        var client = await BulkJobTestData.CreateClientForNewUserAsync(factory, _ct);
        var category = await TestData.CreateCategoryAsync(await factory.CreateAuthenticatedClientAsync());
        var key = $"key-{Guid.NewGuid():N}";

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            BulkJobTestData.SubmitAsync(client, 50, [category.CategoryId], idempotencyKey: key, cancellationToken: _ct)));

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Accepted, response.StatusCode));
        var jobs = await Task.WhenAll(responses.Select(r => r.Content.ReadFromJsonAsync<BulkGenerationJobDto>(_ct)));
        var jobId = Assert.Single(jobs.Select(j => j!.JobId).Distinct());
        Assert.Single(jobs.Select(j => j!.Seed).Distinct());
        Assert.Equal(responses.Length - 1, responses.Count(r => r.Headers.Contains("Idempotent-Replayed")));
        var location = Assert.Single(responses.Select(response => response.Headers.Location).Distinct());
        Assert.Equal(1, await BulkJobTestData.ScalarAsync(factory,
            "SELECT count(*) FROM bulk_generation_jobs WHERE idempotency_key = @key", _ct, ("key", key)));
        Assert.Equal(1, await BulkJobTestData.ScalarAsync(factory,
            "SELECT count(*) FROM outbox_messages WHERE payload->>'jobId' = @jobId", _ct, ("jobId", jobId.ToString())));

        using var different = await BulkJobTestData.SubmitAsync(client, 51, [category.CategoryId], idempotencyKey: key, cancellationToken: _ct);
        await TestData.AssertConflictAsync(different, ConflictCodes.IdempotencyKeyReused, _ct);

        using var otherUser = await BulkJobTestData.CreateClientForNewUserAsync(factory, _ct);
        using var otherUsersJob = await BulkJobTestData.SubmitAsync(otherUser, 51, [category.CategoryId], idempotencyKey: key, cancellationToken: _ct);
        Assert.Equal(HttpStatusCode.Accepted, otherUsersJob.StatusCode);
        Assert.NotEqual(location, otherUsersJob.Headers.Location);
    }

    [Fact]
    public async Task Jobs_are_private_to_their_owner()
    {
        var owner = await BulkJobTestData.CreateClientForNewUserAsync(factory, _ct);
        var stranger = await BulkJobTestData.CreateClientForNewUserAsync(factory, _ct);
        var category = await TestData.CreateCategoryAsync(await factory.CreateAuthenticatedClientAsync());
        var job = await BulkJobTestData.SubmitAcceptedAsync(owner, 10, [category.CategoryId], _ct);

        var foreign = await stranger.GetAsync($"{BulkJobTestData.JobsPath}/{job.JobId}", _ct);
        var strangersList = await stranger.GetFromJsonAsync<PagedResult<BulkGenerationJobDto>>(BulkJobTestData.JobsPath, _ct);
        var anonymous = await factory.CreateClient().GetAsync($"{BulkJobTestData.JobsPath}/{job.JobId}", _ct);

        Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
        Assert.Equal("application/problem+json", foreign.Content.Headers.ContentType?.MediaType);
        Assert.Equal(0, strangersList!.TotalCount);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task History_is_paginated_newest_first_and_filterable_by_status()
    {
        var client = await BulkJobTestData.CreateClientForNewUserAsync(factory, _ct);
        var category = await TestData.CreateCategoryAsync(await factory.CreateAuthenticatedClientAsync());
        var created = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            created.Add((await BulkJobTestData.SubmitAcceptedAsync(client, 10 + i, [category.CategoryId], _ct)).JobId);
        }

        var page1 = await client.GetFromJsonAsync<PagedResult<BulkGenerationJobDto>>($"{BulkJobTestData.JobsPath}?page=1&pageSize=2", _ct);
        var page2 = await client.GetFromJsonAsync<PagedResult<BulkGenerationJobDto>>($"{BulkJobTestData.JobsPath}?page=2&pageSize=2", _ct);
        var pending = await client.GetFromJsonAsync<PagedResult<BulkGenerationJobDto>>($"{BulkJobTestData.JobsPath}?status=pending", _ct);
        var completed = await client.GetFromJsonAsync<PagedResult<BulkGenerationJobDto>>($"{BulkJobTestData.JobsPath}?status=Completed", _ct);
        var invalid = await client.GetAsync($"{BulkJobTestData.JobsPath}?status=Done&pageSize=0", _ct);

        Assert.Equal(3, page1!.TotalCount);
        Assert.Equal(2, page1.TotalPages);
        Assert.Equal([created[2], created[1], created[0]], [.. page1.Items.Select(j => j.JobId), .. page2!.Items.Select(j => j.JobId)]);
        Assert.Equal(3, pending!.TotalCount);
        Assert.Equal(0, completed!.TotalCount);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var problem = await invalid.Content.ReadFromJsonAsync<JsonElement>(_ct);
        Assert.True(problem.GetProperty("errors").TryGetProperty("status", out _));
        Assert.True(problem.GetProperty("errors").TryGetProperty("pageSize", out _));

        using var combinedStatus = await client.GetAsync($"{BulkJobTestData.JobsPath}?status=Retrying,Processing", _ct);
        Assert.Equal(HttpStatusCode.BadRequest, combinedStatus.StatusCode);
        var combinedProblem = await combinedStatus.Content.ReadFromJsonAsync<JsonElement>(_ct);
        Assert.True(combinedProblem.GetProperty("errors").TryGetProperty("status", out _));
    }
}
