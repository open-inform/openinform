// Factories point the host at per-class databases via process-wide environment
// variables (see OpenInformServerFactory), so test classes must run sequentially.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
