// Test classes run one after another. Several tests give a transport or a file writer about 2 s to respond;
// in parallel, script compilation and the tests that fill the thread pool used that time up on the 4-core
// CI runner, and a different test failed each time. This adds about 40 s to the run.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
