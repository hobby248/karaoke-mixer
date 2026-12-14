int passed = 0;
async Task TestAsync(string name, Func<Task> run) { await run(); passed++; Console.WriteLine("PASS " + name); }
await ClientChecks.RunAsync(TestAsync);
Console.WriteLine($"Tuning checks: {passed}/{passed} passed; synthetic only, no NAS or user data.");
