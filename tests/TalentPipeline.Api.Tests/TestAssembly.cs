// Run test classes one at a time. Hangfire keeps process-wide state (its log provider and queue signals) that each
// test host replaces on start-up. When hosts overlap, disposing one host breaks the background workers of the
// others, and resume-processing jobs stall until the tests time out.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
