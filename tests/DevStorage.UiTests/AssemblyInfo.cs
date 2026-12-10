// Two instances of the app driving the same desktop at once fight over focus
// and the automation tree. These tests are slow and serial by nature.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
