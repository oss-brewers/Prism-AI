namespace Prism.Agents.Sandbox.Container;

/// <summary>A language the container provider runs (design 10, section 6): the file its program is written to, its runner, which reads the
/// inputs and writes what <c>main</c> returns as the result, the command that runs it, the command that keeps an idle sandbox alive, and the
/// command that reads the kernel release a sandbox sees (design 10, section 2).</summary>
internal sealed record ContainerLanguage(string Name, string CodeFile, string RunnerFile, string RunnerSource, IReadOnlyList<string> Run,
    IReadOnlyList<string> Idle, IReadOnlyList<string> KernelRelease)
{
    /// <summary>The folder of the sandbox's volume.</summary>
    public const string Root = "/sandbox";

    /// <summary>The runner, the program and its inputs; owned by root and read-only to the program.</summary>
    public const string RunFolder = Root + "/run";

    /// <summary>Where the runner writes the result.</summary>
    public const string ResultFolder = Root + "/result";

    /// <summary>The work folder: the program's working directory, where files are copied in and out.</summary>
    public const string WorkFolder = Root + "/work";

    /// <summary>The result file.</summary>
    public const string ResultFile = ResultFolder + "/result.json";

    // Prism-RAG's runners (ContainerSandbox), with the folders of a sandbox that lives across executions: the stale result is removed first.
    private const string PythonRunner = """
        import json, os, sys, traceback
        RESULT = '/sandbox/result/result.json'
        try:
            os.remove(RESULT)
        except FileNotFoundError:
            pass
        with open('/sandbox/run/inputs.json') as f:
            inputs = json.load(f)
        scope = {'__name__': '__sandbox__', 'inputs': inputs}
        with open('/sandbox/run/main.py') as f:
            source = f.read()
        result = None
        try:
            exec(compile(source, 'main.py', 'exec'), scope)
            main = scope.get('main')
            result = main(**inputs) if callable(main) else None
        except SystemExit:
            raise
        except BaseException:
            traceback.print_exc()
            sys.stdout.flush()
            sys.exit(1)
        sys.stdout.flush()
        if result is not None:
            with open(RESULT, 'w') as f:
                json.dump(result, f)
        """;

    private const string JavaScriptRunner = """
        const fs = require('fs');
        const RESULT = '/sandbox/result/result.json';
        try { fs.unlinkSync(RESULT); } catch (error) { }
        const inputs = JSON.parse(fs.readFileSync('/sandbox/run/inputs.json', 'utf8'));
        const source = fs.readFileSync('/sandbox/run/main.js', 'utf8');
        (async () => {
          const module = { exports: {} };
          const body = new Function('module', 'exports', 'require', 'inputs', source + '\n;return typeof main === "function" ? main : (typeof module.exports === "function" ? module.exports : module.exports.main);');
          const main = body(module, module.exports, require, inputs);
          const result = typeof main === 'function' ? await main(inputs) : undefined;
          if (result !== undefined) fs.writeFileSync(RESULT, JSON.stringify(result));
        })().catch(error => { console.error(error && error.stack ? error.stack : String(error)); process.exitCode = 1; });
        """;

    /// <summary>Python, whose <c>main(**inputs)</c> returns the result.</summary>
    public static ContainerLanguage Python { get; } = new("python", "main.py", "run.py", PythonRunner, ["python", "-I", "-u", RunFolder + "/run.py"],
        ["python", "-I", "-c", "import time\nwhile True:\n    time.sleep(3600)"], ["python", "-I", "-c", "import os; print(os.uname().release)"]);

    /// <summary>JavaScript on Node.js, whose <c>main(inputs)</c> returns the result.</summary>
    public static ContainerLanguage JavaScript { get; } = new("javascript", "main.js", "run.js", JavaScriptRunner, ["node", RunFolder + "/run.js"],
        ["node", "-e", "setInterval(() => {}, 3600000)"], ["node", "-e", "console.log(require('os').release())"]);

    /// <summary>The languages, in order.</summary>
    public static IReadOnlyList<ContainerLanguage> All { get; } = [Python, JavaScript];

    /// <summary>The language of a name, compared without regard to case; null when the provider does not run it.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The language.</returns>
    public static ContainerLanguage? Find(string? name) => All.FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));
}
