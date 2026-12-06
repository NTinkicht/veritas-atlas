namespace VeritasAtlas.Domain.Provenance;

/// <summary>
/// VER-P1-03 slice 1 (#477): pure floor for when a source whose latest fetch attempts failed may be
/// scheduled again, derived from the persisted attempt ledger with the existing
/// <see cref="FetchRetryPolicy"/>. The publisher's Retry-After is not persisted, so this is only a
/// lower bound; the runner additionally honours the exact in-process deadline. A stop decision
/// (not retryable, attempts exhausted) still waits the maximum admitted delay, never one interval.
/// </summary>
public static class ScheduledRefreshBackoff
{
    public static DateTime NotBeforeUtc(DateTime lastFailureUtc, int consecutiveFailures, int? httpStatus, string? failureClass)
    {
        var attempt = Math.Max(1, consecutiveFailures);
        FetchRetryObservation? observation = httpStatus is { } status
            ? FetchRetryObservationFactory.FromHttpResponse(attempt, status, null, new DateTimeOffset(lastFailureUtc, TimeSpan.Zero))
            : failureClass switch
            {
                "network" => FetchRetryObservationFactory.FromTransportFailure(attempt, FetchRetryFailure.Network),
                "timeout" => FetchRetryObservationFactory.FromTransportFailure(attempt, FetchRetryFailure.Timeout),
                "size_limit" => FetchRetryObservationFactory.FromTransportFailure(attempt, FetchRetryFailure.SizeLimit),
                _ => FetchRetryObservationFactory.FromTransportFailure(attempt, FetchRetryFailure.PolicyDenied),
            };
        var decision = FetchRetryPolicy.Decide(SourceFetchRetrySchedule.Default, observation);
        var delay = decision.Retry ? decision.Delay : SourceFetchRetrySchedule.MaxAdmittedDelay;
        return DateTime.SpecifyKind(lastFailureUtc, DateTimeKind.Utc).Add(delay);
    }
}
