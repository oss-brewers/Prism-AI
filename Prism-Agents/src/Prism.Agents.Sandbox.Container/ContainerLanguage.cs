namespace Prism.Agents.Sandbox.Container;

/// <summary>A language the container provider runs (design 10, sections 3 and 6): the files its program and its runner are written to, the
/// runner's client and interpreter, the command that runs the client, the command that keeps an idle sandbox alive, the command that reads the
/// kernel release a sandbox sees (design 10, section 2), and the command that reads what an execution used of the sandbox's limits.</summary>
/// <remarks>A sandbox keeps one interpreter per language for its session (SBX-4): the first execution starts it, and each execution's client
/// asks it, over a socket in the temporary folder, to run the program in the globals that earlier programs left, with the program's output and
/// error streams carried back on two more connections. The interpreter runs as the programs' user and is the session's state, not a boundary:
/// the container is. When it ends, killed at a limit or by the program, the client says so (<c>status.json</c>), and the next client starts
/// another, which finds the marker of the one before and reports the reset. Prism-RAG's convention is kept: a program may define <c>main</c>,
/// which is called with the inputs, and what it returns is the result.</remarks>
internal sealed record ContainerLanguage(string Name, string CodeFile, string ClientFile, string ClientSource, string KernelFile, string KernelSource,
    IReadOnlyList<string> Run, IReadOnlyList<string> Idle, IReadOnlyList<string> KernelRelease, IReadOnlyList<string> Usage)
{
    /// <summary>The folder of the sandbox's volume.</summary>
    public const string Root = "/sandbox";

    /// <summary>The runner, the program and its inputs; owned by root and read-only to the program.</summary>
    public const string RunFolder = Root + "/run";

    /// <summary>Where the runner writes the result and its status.</summary>
    public const string ResultFolder = Root + "/result";

    /// <summary>The work folder: the program's working directory, where files are copied in and out.</summary>
    public const string WorkFolder = Root + "/work";

    /// <summary>The result file, in the archive of the result folder.</summary>
    public const string ResultEntry = "result/result.json";

    /// <summary>The status file of the client, in the archive of the result folder.</summary>
    public const string StatusEntry = "result/status.json";

    private const string PythonKernel = """
        import json, os, signal, socket, sys, traceback
        SOCK = '/tmp/.prism-kernel-python'
        MARK = SOCK + '.started'
        RESULT = '/sandbox/result/result.json'
        KERNEL = os.getpid()
        scope = {'__name__': '__sandbox__', '__builtins__': __builtins__}
        control = None
        def on_cpu_limit(signum, frame):
            try:
                control.sendall(b'xcpu\n')
            finally:
                os._exit(152)
        signal.signal(signal.SIGXCPU, on_cpu_limit)
        try:
            os.remove(SOCK)
        except FileNotFoundError:
            pass
        server = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
        server.bind(SOCK)
        server.listen(8)
        open(MARK, 'w').close()
        def accept():
            found = {}
            server.settimeout(None)
            try:
                while len(found) < 3:
                    conn, _ = server.accept()
                    server.settimeout(5)
                    conn.settimeout(5)
                    tag = conn.recv(1)
                    conn.settimeout(None)
                    if tag in (b'c', b'o', b'e') and tag not in found:
                        found[tag] = conn
                    else:
                        conn.close()
                return found[b'c'], found[b'o'], found[b'e']
            except OSError:
                for conn in found.values():
                    conn.close()
                return None
        def command(conn):
            data = b''
            while b'\n' not in data:
                chunk = conn.recv(64)
                if not chunk:
                    return None
                data += chunk
            return data.split(b'\n', 1)[0]
        def run(out, err):
            sys.stdout.flush()
            sys.stderr.flush()
            saved = (os.dup(1), os.dup(2))
            os.dup2(out.fileno(), 1)
            os.dup2(err.fileno(), 2)
            code = 0
            try:
                os.chdir('/sandbox/work')
                try:
                    os.remove(RESULT)
                except FileNotFoundError:
                    pass
                with open('/sandbox/run/inputs.json') as f:
                    inputs = json.load(f)
                with open('/sandbox/run/main.py') as f:
                    source = f.read()
                scope['inputs'] = inputs
                scope.pop('main', None)
                exec(compile(source, 'main.py', 'exec'), scope)
                main = scope.get('main')
                result = main(**inputs) if callable(main) else None
                if result is not None:
                    with open(RESULT, 'w') as f:
                        json.dump(result, f)
            except SystemExit as stop:
                if stop.code is None:
                    code = 0
                elif isinstance(stop.code, int):
                    code = stop.code & 0xFF
                else:
                    print(stop.code, file=sys.stderr)
                    code = 1
            except BaseException:
                kind, error, trace = sys.exc_info()
                traceback.print_exception(kind, error, trace.tb_next)
                code = 1
            finally:
                try:
                    sys.stdout.flush()
                    sys.stderr.flush()
                except BaseException:
                    pass
                os.dup2(saved[0], 1)
                os.dup2(saved[1], 2)
                os.close(saved[0])
                os.close(saved[1])
            return code
        while True:
            accepted = accept()
            if accepted is None:
                continue
            control, out, err = accepted
            try:
                if command(control) == b'run':
                    code = run(out, err)
                    if os.getpid() != KERNEL:
                        os._exit(code)
                    out.close()
                    err.close()
                    control.sendall(b'%d\n' % code)
            except OSError:
                pass
            finally:
                for conn in (control, out, err):
                    try:
                        conn.close()
                    except OSError:
                        pass
                control = None
        """;

    private const string PythonClient = """
        import json, os, select, socket, subprocess, sys, time
        SOCK = '/tmp/.prism-kernel-python'
        MARK = SOCK + '.started'
        STATUS = '/sandbox/result/status.json'
        def connect(tag):
            conn = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
            try:
                conn.connect(SOCK)
                conn.sendall(tag)
            except OSError:
                conn.close()
                raise
            return conn
        def status(**values):
            with open(STATUS, 'w') as f:
                json.dump(values, f)
        reset = False
        try:
            os.remove(STATUS)
        except FileNotFoundError:
            pass
        try:
            control = connect(b'c')
        except OSError:
            reset = os.path.exists(MARK)
            subprocess.Popen([sys.executable, '-I', '-u', '/sandbox/run/kernel.py'], cwd='/sandbox/work', stdin=subprocess.DEVNULL,
                stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, start_new_session=True)
            control = None
            for _ in range(400):
                try:
                    control = connect(b'c')
                    break
                except OSError:
                    time.sleep(0.025)
            if control is None:
                sys.stderr.write('The interpreter of the sandbox did not start.\n')
                sys.exit(1)
        out = connect(b'o')
        err = connect(b'e')
        status(reset=reset)
        control.sendall(b'run\n')
        open_streams = {out: 1, err: 2}
        reply = b''
        code = None
        done = 0.0
        while True:
            wait = None if code is None else 0.2 - (time.monotonic() - done)
            if code is not None and (not open_streams or wait <= 0):
                break
            watched = list(open_streams) + ([control] if code is None else [])
            readable, _, _ = select.select(watched, [], [], wait)
            for conn in readable:
                data = conn.recv(65536)
                if conn is control:
                    reply += data
                    if not data or b'\n' in reply:
                        code = reply.split(b'\n', 1)[0] if b'\n' in reply else b'ended'
                        done = time.monotonic()
                elif not data:
                    del open_streams[conn]
                else:
                    view = memoryview(data)
                    while view:
                        view = view[os.write(open_streams[conn], view):]
        if code in (b'ended', b'xcpu'):
            try:
                os.remove(MARK)
            except FileNotFoundError:
                pass
            status(reset=reset, ended=True)
            sys.stderr.write('\nThe interpreter of the sandbox ended, so what earlier programs kept in memory is gone; the files remain.\n')
            sys.exit(152 if code == b'xcpu' else 137)
        sys.exit(int(code))
        """;

    private const string PythonStats = """
        import json, os, stat
        def read(path):
            try:
                with open(path) as f:
                    return f.read()
            except OSError:
                return ''
        def field(text, name):
            for line in text.splitlines():
                parts = line.split()
                if len(parts) == 2 and parts[0] == name and parts[1].isdigit():
                    return int(parts[1])
            return 0
        work = 0
        for root, folders, files in os.walk('/sandbox/work'):
            for name in files:
                try:
                    info = os.lstat(os.path.join(root, name))
                    if stat.S_ISREG(info.st_mode):
                        work += info.st_size
                except OSError:
                    pass
        try:
            disk = os.statvfs('/tmp')
            temp = disk.f_bavail * disk.f_frsize
        except OSError:
            temp = -1
        print(json.dumps({
            'oom': field(read('/sys/fs/cgroup/memory.events'), 'oom_kill') or field(read('/sys/fs/cgroup/memory/memory.oom_control'), 'oom_kill'),
            'pids': field(read('/sys/fs/cgroup/pids.events'), 'max') or field(read('/sys/fs/cgroup/pids/pids.events'), 'max'),
            'work': work, 'tempFree': temp}))
        """;

    private const string JavaScriptKernel = """
        const fs = require('fs'), net = require('net'), vm = require('vm'), { Console } = require('console');
        const SOCK = '/tmp/.prism-kernel-javascript', MARK = SOCK + '.started', RESULT = '/sandbox/result/result.json';
        class Exit { constructor(code) { this.code = code; } }
        const context = vm.createContext({
          require, Buffer, URL, URLSearchParams, TextEncoder, TextDecoder, AbortController, structuredClone, queueMicrotask,
          setTimeout, clearTimeout, setInterval, clearInterval, setImmediate, clearImmediate, fetch: globalThis.fetch,
        });
        let current = null;
        const shown = error => error && error.stack
          ? error.stack.split('\n').filter(line => !/\/sandbox\/run\/kernel\.js|\(node:|at node:/.test(line)).join('\n')
          : String(error);
        process.on('uncaughtException', error => { if (current) { current.err.write(shown(error) + '\n'); } });
        process.on('unhandledRejection', error => { if (current) { current.err.write(shown(error) + '\n'); } });
        process.on('SIGXCPU', () => { try { if (current) { current.control.write('xcpu\n'); } } finally { process.exit(152); } });
        const ended = stream => new Promise(resolve => stream.end(resolve));
        async function run(control, out, err) {
          current = { control, out, err };
          context.console = new Console({ stdout: out, stderr: err });
          context.process = Object.create(process, {
            stdout: { value: out }, stderr: { value: err }, exit: { value: code => { throw new Exit(code); } },
          });
          let code = 0;
          try {
            process.chdir('/sandbox/work');
            try { fs.unlinkSync(RESULT); } catch (error) { }
            const inputs = JSON.parse(fs.readFileSync('/sandbox/run/inputs.json', 'utf8'));
            const source = fs.readFileSync('/sandbox/run/main.js', 'utf8');
            const module = { exports: {} };
            Object.assign(context, { inputs, module, exports: module.exports });
            const before = context.main;
            vm.runInContext(source, context, { filename: 'main.js' });
            let main = context.main !== before ? context.main : undefined;
            if (typeof main !== 'function') { main = typeof module.exports === 'function' ? module.exports : module.exports.main; }
            const result = typeof main === 'function' ? await main(inputs) : undefined;
            if (result !== undefined) { fs.writeFileSync(RESULT, JSON.stringify(result)); }
          } catch (error) {
            if (error instanceof Exit) { code = (error.code ?? 0) & 255; }
            else { err.write(shown(error) + '\n'); code = 1; }
          }
          await ended(out);
          await ended(err);
          current = null;
          control.end(code + '\n');
        }
        try { fs.unlinkSync(SOCK); } catch (error) { }
        let waiting = {};
        const server = net.createServer(conn => {
          conn.once('data', chunk => {
            const tag = String.fromCharCode(chunk[0]);
            if (!'coe'.includes(tag) || waiting[tag]) { conn.destroy(); return; }
            waiting[tag] = conn;
            if (tag === 'c') {
              let text = chunk.subarray(1).toString();
              const check = () => {
                if (!text.includes('\n')) { return false; }
                const go = () => {
                  const { c, o, e } = waiting;
                  if (!o || !e) { setTimeout(go, 10); return; }
                  waiting = {};
                  if (text.split('\n')[0] === 'run') { run(c, o, e); } else { c.destroy(); o.destroy(); e.destroy(); }
                };
                go();
                return true;
              };
              if (!check()) { conn.on('data', more => { text += more.toString(); check(); }); }
            }
          });
        });
        server.listen(SOCK, () => fs.writeFileSync(MARK, ''));
        """;

    private const string JavaScriptClient = """
        const fs = require('fs'), net = require('net'), { spawn } = require('child_process');
        const SOCK = '/tmp/.prism-kernel-javascript', MARK = SOCK + '.started', STATUS = '/sandbox/result/status.json';
        const connect = tag => new Promise((resolve, reject) => {
          const conn = net.createConnection(SOCK);
          conn.once('connect', () => { conn.write(tag); resolve(conn); });
          conn.once('error', reject);
        });
        const pause = ms => new Promise(resolve => setTimeout(resolve, ms));
        (async () => {
          try { fs.unlinkSync(STATUS); } catch (error) { }
          let reset = false, control = null;
          try { control = await connect('c'); } catch (error) {
            reset = fs.existsSync(MARK);
            spawn(process.execPath, ['/sandbox/run/kernel.js'], { cwd: '/sandbox/work', detached: true, stdio: 'ignore' }).unref();
            for (let i = 0; i < 400 && !control; i++) { try { control = await connect('c'); } catch (again) { await pause(25); } }
            if (!control) { process.stderr.write('The interpreter of the sandbox did not start.\n'); process.exit(1); }
          }
          const out = await connect('o'), err = await connect('e');
          fs.writeFileSync(STATUS, JSON.stringify({ reset }));
          let open = 2, reply = '', finished = false;
          const finish = () => {
            if (finished) { return; }
            finished = true;
            const line = reply.includes('\n') ? reply.split('\n')[0] : 'ended';
            if (line === 'ended' || line === 'xcpu') {
              try { fs.unlinkSync(MARK); } catch (error) { }
              fs.writeFileSync(STATUS, JSON.stringify({ reset, ended: true }));
              process.stderr.write('\nThe interpreter of the sandbox ended, so what earlier programs kept in memory is gone; the files remain.\n');
              process.exit(line === 'xcpu' ? 152 : 137);
            }
            process.exit(Number(line));
          };
          const closed = () => { if (--open === 0 && reply !== null && controlDone) { finish(); } };
          let controlDone = false;
          out.on('data', d => process.stdout.write(d)); out.on('close', closed); out.on('error', () => { });
          err.on('data', d => process.stderr.write(d)); err.on('close', closed); err.on('error', () => { });
          control.on('data', d => { reply += d.toString(); });
          control.on('error', () => { });
          control.on('close', () => { controlDone = true; if (open === 0) { finish(); } else { setTimeout(finish, 200); } });
          control.write('run\n');
        })();
        """;

    private const string JavaScriptStats = """
        const fs = require('fs'), path = require('path');
        const read = file => { try { return fs.readFileSync(file, 'utf8'); } catch (error) { return ''; } };
        const field = (text, name) => {
          for (const line of text.split('\n')) { const parts = line.trim().split(/\s+/); if (parts.length === 2 && parts[0] === name && /^\d+$/.test(parts[1])) { return Number(parts[1]); } }
          return 0;
        };
        let work = 0;
        const walk = folder => {
          let entries;
          try { entries = fs.readdirSync(folder, { withFileTypes: true }); } catch (error) { return; }
          for (const entry of entries) {
            const full = path.join(folder, entry.name);
            if (entry.isDirectory()) { walk(full); } else if (entry.isFile()) { try { work += fs.lstatSync(full).size; } catch (error) { } }
          }
        };
        walk('/sandbox/work');
        let temp = -1;
        try { const disk = fs.statfsSync('/tmp'); temp = disk.bavail * disk.bsize; } catch (error) { }
        console.log(JSON.stringify({
          oom: field(read('/sys/fs/cgroup/memory.events'), 'oom_kill') || field(read('/sys/fs/cgroup/memory/memory.oom_control'), 'oom_kill'),
          pids: field(read('/sys/fs/cgroup/pids.events'), 'max') || field(read('/sys/fs/cgroup/pids/pids.events'), 'max'),
          work, tempFree: temp,
        }));
        """;

    /// <summary>Python, whose <c>main(**inputs)</c> returns the result.</summary>
    public static ContainerLanguage Python { get; } = new("python", "main.py", "run.py", PythonClient, "kernel.py", PythonKernel, ["python", "-I", "-u", RunFolder + "/run.py"],
        ["python", "-I", "-c", "import time\nwhile True:\n    time.sleep(3600)"], ["python", "-I", "-c", "import os; print(os.uname().release)"], ["python", "-I", "-c", PythonStats]);

    /// <summary>JavaScript on Node.js, whose <c>main(inputs)</c> returns the result.</summary>
    public static ContainerLanguage JavaScript { get; } = new("javascript", "main.js", "run.js", JavaScriptClient, "kernel.js", JavaScriptKernel, ["node", RunFolder + "/run.js"],
        ["node", "-e", "setInterval(() => {}, 3600000)"], ["node", "-e", "console.log(require('os').release())"], ["node", "-e", JavaScriptStats]);

    /// <summary>The languages, in order.</summary>
    public static IReadOnlyList<ContainerLanguage> All { get; } = [Python, JavaScript];

    /// <summary>The language of a name, compared without regard to case; null when the provider does not run it.</summary>
    /// <param name="name">The name.</param>
    /// <returns>The language.</returns>
    public static ContainerLanguage? Find(string? name) => All.FirstOrDefault(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase));
}
