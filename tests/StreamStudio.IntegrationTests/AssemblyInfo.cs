// These tests drive real MediaMTX/FFmpeg processes and browsers against real-time deadlines, so they run one at a
// time: in parallel they compete for the CPU with each other and turn a slow step into a false failure.
[assembly: Xunit.v3.Parallelization(Mode = Xunit.Sdk.ParallelMode.None)]
