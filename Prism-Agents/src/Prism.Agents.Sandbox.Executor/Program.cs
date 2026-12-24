using Prism.Agents.Sandbox.Executor;

// The executor service (design 10, section 9): the remote sandbox protocol 1.1 over the container provider of this machine.
var app = ExecutorApplication.Create(args);
await app.RunAsync();
