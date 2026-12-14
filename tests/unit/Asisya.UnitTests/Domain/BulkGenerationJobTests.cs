using Asisya.Domain.Common;
using Asisya.Domain.Products;

namespace Asisya.UnitTests.Domain;

public sealed class BulkGenerationJobTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 15, 0, 0, TimeSpan.Zero);
    private static readonly string Fingerprint = new('a', BulkGenerationJob.FingerprintLength);

    private static BulkGenerationJob NewJob() =>
        BulkGenerationJob.Create(Guid.CreateVersion7(Now), 7, 100, [1, 2], 42, "key-1", Fingerprint, Now);

    [Fact]
    public void Create_rejects_non_utc_timestamps()
    {
        Assert.Throws<DomainException>(() =>
            BulkGenerationJob.Create(Guid.CreateVersion7(), 7, 1, [1], 1, null, Fingerprint, Now.ToOffset(TimeSpan.FromHours(-5))));
    }

    [Fact]
    public void A_retried_job_completes_only_after_inserting_the_requested_count()
    {
        var job = NewJob();
        Assert.Equal(BulkGenerationJobStatus.Pending, job.Status);
        Assert.Throws<InvalidOperationException>(() => job.Complete(100, Now));
        Assert.Throws<InvalidOperationException>(() => job.ScheduleRetry("x", Now, Now.AddSeconds(5)));
        Assert.Throws<InvalidOperationException>(() => job.Fail("x", Now));

        job.StartAttempt(Now);
        job.ScheduleRetry("Temporary database or network error.", Now.AddSeconds(1), Now.AddSeconds(10));

        Assert.Equal(BulkGenerationJobStatus.Retrying, job.Status);
        Assert.Equal("Temporary database or network error.", job.FailureReason);
        Assert.Null(job.CompletedAt);
        Assert.Equal(Now.AddSeconds(10), job.NextRetryAt);

        job.StartAttempt(Now.AddSeconds(10));
        Assert.Throws<DomainException>(() => job.Complete(99, Now.AddSeconds(11)));
        Assert.Equal(BulkGenerationJobStatus.Processing, job.Status);

        job.Complete(100, Now.AddSeconds(12));

        Assert.Equal(BulkGenerationJobStatus.Completed, job.Status);
        Assert.Equal(100, job.InsertedCount);
        Assert.Equal(2, job.AttemptCount);
        Assert.Null(job.NextRetryAt);
        Assert.Null(job.FailureReason);
        Assert.Equal(Now.AddSeconds(12), job.CompletedAt);
        Assert.Equal(TimeSpan.FromSeconds(2), job.Duration);
        Assert.True(job.IsTerminal);
        Assert.Throws<InvalidOperationException>(() => job.MarkRecoveryQueued(Now.AddSeconds(13)));
        Assert.Throws<InvalidOperationException>(() => job.StartAttempt(Now.AddSeconds(13)));
        Assert.Throws<InvalidOperationException>(() => job.Fail("x", Now.AddSeconds(13)));
    }

    [Fact]
    public void Fail_is_terminal_and_keeps_a_bounded_reason()
    {
        var job = NewJob();
        job.StartAttempt(Now);

        job.Fail(new string('x', 2_000), Now.AddSeconds(1));

        Assert.Equal(BulkGenerationJobStatus.Failed, job.Status);
        Assert.Equal(BulkGenerationJob.FailureReasonMaxLength, job.FailureReason!.Length);
        Assert.Equal(Now.AddSeconds(1), job.CompletedAt);
        Assert.True(job.IsTerminal);
        Assert.Throws<InvalidOperationException>(() => job.MarkRecoveryQueued(Now.AddSeconds(2)));
        Assert.Throws<InvalidOperationException>(() => job.StartAttempt(Now.AddSeconds(2)));
    }
}
