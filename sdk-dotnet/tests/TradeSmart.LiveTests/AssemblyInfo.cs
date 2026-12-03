using Xunit.Sdk;
using Xunit.v3;

// The live suite runs serially: one call at a time against the real service (LiveGate refuses otherwise).
[assembly: Parallelization(Mode = ParallelMode.None)]
