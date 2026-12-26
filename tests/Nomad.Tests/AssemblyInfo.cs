using Xunit;

// Тести використовують тимчасові каталоги та спільний процес (Job Object/порти),
// тому виконуються послідовно.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
