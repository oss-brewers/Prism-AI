using LayoutSpike;

if (args.Length == 0)
{
    Console.Error.WriteLine("usage: layout-spike <inspect|generate|run|child|trial> [options]");
    return 2;
}

var options = Options.Parse(args.AsSpan(1));
return args[0] switch
{
    "inspect" => Inspect.Run(options),
    "generate" => LayoutSpike.Golden.Generator.Run(options),
    "overlay" => Overlay.Run(options),
    "run" => RunCommand.Run(options),
    "probe" => Probe.Run(options),
    "child" => ChildCommand.Run(options),
    "trial" => TrialCommand.Run(options),
    _ => Fail($"unknown command '{args[0]}'"),
};

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 2;
}
