using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

const string E = "\u001b[";
var output = Environment.GetEnvironmentVariable("SPIKE_OUTPUT")!;
var socket = Environment.GetEnvironmentVariable("SPIKE_SOCKET")!;
var window = Environment.GetEnvironmentVariable("KITTY_WINDOW_ID")!;
var cols = int.Parse(Environment.GetEnvironmentVariable("SPIKE_COLS")!);
var rows = int.Parse(Environment.GetEnvironmentVariable("SPIKE_ROWS")!);
Directory.CreateDirectory(output);
var results = new List<Result>();
var perf = new List<Sample>();
var client = new Remote(socket, window);
int exit = 1;
var budget = Stopwatch.StartNew();
void Progress(string message) => File.AppendAllText(Path.Combine(output,"progress.log"), $"{budget.Elapsed.TotalSeconds:F2}s {message}\n");
void CheckBudget()
{
    if (budget.Elapsed > TimeSpan.FromSeconds(100)) throw new TimeoutException("Probe exceeded 100s cooperative budget");
}
Progress("Child started");
try
{
    var deadline = Stopwatch.StartNew();
    while (true)
    {
        try { client.Read(); break; }
        catch when (deadline.Elapsed < TimeSpan.FromSeconds(10)) { Thread.Sleep(100); }
    }
    Progress("Remote control ready");
    var dimensions = client.Size();
    File.WriteAllText(Path.Combine(output, "size.txt"), $"{dimensions.Cols}x{dimensions.Rows}");
    if (dimensions != (cols, rows))
        throw new InvalidOperationException($"Requested {cols}x{rows}, actual {dimensions}.");
    // DSR is a PTY round trip, not a sleep or a remote-control ordering assumption.
    Run("stty", ["-icanon", "-echo", "min", "1", "time", "0"]);
    Progress("PTY configured");
    void Sync()
    {
        CheckBudget();
        Write(E + "6n");
        var reply = new StringBuilder();
        var buffer = new byte[128];
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < 1500)
        {
            var poll = new Native.PollFd { Fd = 0, Events = 1 };
            int ready = Native.poll(ref poll, 1, Math.Max(1, 1500-(int)timer.ElapsedMilliseconds));
            if (ready <= 0 || (poll.Revents & 1) == 0) break;
            int n = (int)Native.read(0, buffer, (nuint)buffer.Length);
            if (n <= 0) break;
            reply.Append(Encoding.ASCII.GetString(buffer, 0, n));
            if (Regex.IsMatch(reply.ToString(), @"\x1b\[\d+;\d+R")) return;
        }
        throw new IOException("No terminal DSR reply: " + reply);
    }
    void Reset(string id)
    {
        Write(E+"?1049l"+E+"0m"+E+"?7l"+E+"2J"+E+"H");
        if (id == "T16")
        {
            Write(E+"?7h");
            for (var y=0;y<rows+4;y++) Write($"history-{y:D3}\r\n");
            Write(E+"?7l"+E+"2J"+E+"H");
        }
        if (id == "T23") Write(E+"?1049h"+E+"2J");
        for (var y=0;y<rows;y++)
        {
            Write(Pos(y,0)+E+"0m");
            if (id == "T08")
            {
                Write("A  B"+E+"44m"+new string(' ', 12)+E+"0m");
                continue;
            }
            var line = id switch
            {
                "T02" => "Кириллица текст ",
                "T03" => "┌─┬─┐│└─┴─┘ ",
                "T17" or "T19" => "界😀",
                "T18" => "e\u0301a\u0308",
                _ => "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ"
            };
            var style = id switch
            {
                "T04" => "31;44",
                "T05" => "38;5;172;48;5;24",
                "T06" => "38;2;13;179;241;48;2;87;20;98",
                "T07" => "1;3;4;7",
                _ => "0"
            };
            // Per-row variation and distinct neighboring cells make misplaced restores visible.
            Write(E+style+"m");
            if (id is "T17" or "T19" or "T18")
            {
                for (int x=0;x<cols-4;x+=4) Write(Pos(y,x)+line);
            }
            else
            {
                var text = string.Concat(Enumerable.Repeat(line, cols)).Substring(0,cols);
                Write((y%10).ToString()+text[1..]);
            }
        }
        if (id == "T20")
            Write(E+"?7h"+Pos(1,0)+new string('W',cols+3)+E+"?7l");
        if (id == "T25")
            Write(Pos(3,8)+"\u001b]8;;https://example.invalid\u001b\\LINK\u001b]8;;\u001b\\");
        Write(E+"0m"+E+"?7h"+E+"2 q"+E+"?25h"+Pos(1,3));
        Sync();
    }
    string Capture() => client.Read();
    var center = new Region(6,4,Math.Min(24,cols-6),Math.Min(7,rows-4));
    void ScreenShot(string dir,string name)
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("DISPLAY") is null) return;
        Thread.Sleep(150); // render settling only; DSR has already verified PTY processing
        Run("import", ["-window","root",Path.Combine(dir,name+".png")]);
    }
    void Test(string id, Region region, int repetitions=1)
    {
        CheckBudget();
        Progress($"START {id} ({repetitions} cycles)");
        var dir = Path.Combine(output,"scenarios",id);
        Directory.CreateDirectory(dir);
        try
        {
            Reset(id);
            bool screenshots = cols==80 && id is ("T01" or "T06" or "T08" or "T17");
            bool rawEqual=true;
            var maxDiff=0;
            for (int i=0;i<repetitions;i++)
            {
                CheckBudget();
                if (i%10==0 && repetitions>1) Progress($"{id} cycle {i+1}/{repetitions}");
                if (id=="T12") region = new Region(6,4, 8+i%17, 3+i%5);
                if (id=="T14") region = new Region(4+i%12,3+i%8,12,4);
                var beforeRaw=Capture();
                if (i==0) File.WriteAllText(Path.Combine(dir,"before.ansi"),beforeRaw);
                var before=Screen.Parse(beforeRaw,cols,rows);
                var snapshot=Screen.Parse(Capture(),cols,rows);
                if (before.Difference(snapshot,null)!=0) throw new IOException("Capture differs from control snapshot");
                if (!snapshot.Safe(region)) throw new NotSupportedException("Region splits a wide character");
                var historyBefore=client.Read("all");
                if (screenshots && i==0) ScreenShot(dir,"before");
                var popup=new StringBuilder(E+"?7l"+E+"0m"+E+"97;45m");
                for(int y=region.Y;y<region.Y+region.H;y++)
                    popup.Append(Pos(y,region.X)).Append(new string('#',region.W));
                popup.Append(E+"0m"+E+"?7h"+Pos(0,0));
                Write(popup.ToString()); Sync();
                var duringRaw=Capture();
                File.WriteAllText(Path.Combine(dir,"during.ansi"),duringRaw);
                if (screenshots && i==0) ScreenShot(dir,"during");
                var during=Screen.Parse(duringRaw,cols,rows);
                int inside=before.Difference(during,region), outside=before.Difference(during,region,true);
                if (inside==0 || outside!=0 || !during.ContainsPopup(region))
                    throw new Exception($"Popup verification failed: inside={inside}, outside={outside}");
                Write(snapshot.Restore(region)); Sync();
                var afterRaw=Capture();
                File.WriteAllText(Path.Combine(dir,"after.ansi"),afterRaw);
                if (screenshots && i==0)
                {
                    ScreenShot(dir,"after");
                    Run("compare", [Path.Combine(dir,"before.png"),Path.Combine(dir,"after.png"),Path.Combine(dir,"diff.png")], true);
                }
                var after=Screen.Parse(afterRaw,cols,rows);
                int diff=before.Difference(after,null);
                maxDiff=Math.Max(maxDiff,diff);
                rawEqual &= beforeRaw==afterRaw;
                var historyAfter=client.Read("all");
                bool historyEqual=History(historyBefore,rows)==History(historyAfter,rows);
                File.WriteAllText(Path.Combine(dir,"diff.txt"),$"cell differences={diff}; cursor={before.Cursor==after.Cursor}; wrap={before.Wrap.SequenceEqual(after.Wrap)}; history={historyEqual}; raw={rawEqual}; during outside={outside}");
                if(diff!=0 || before.Cursor!=after.Cursor || !before.Wrap.SequenceEqual(after.Wrap) || !historyEqual)
                    throw new Exception(File.ReadAllText(Path.Combine(dir,"diff.txt")));
            }
            results.Add(new(id,"PASS",$"{repetitions} cycle(s); cells={maxDiff}; raw equality={rawEqual}"));
        }
        catch(NotSupportedException e) { results.Add(new(id,"UNSUPPORTED",e.Message)); }
        catch(IOException e) { results.Add(new(id,"ERROR",e.Message)); throw; }
        catch(TimeoutException e) { results.Add(new(id,"ERROR",e.Message)); throw; }
        catch(Exception e) { results.Add(new(id,"FAIL",e.Message)); }
        finally { Progress($"{id}: {results.LastOrDefault()?.Status}"); SaveEvidence(); }
    }
    string History(string value,int height)
    {
        var lines=value.Split('\n');
        return string.Join('\n',lines.Take(Math.Max(0,lines.Length-height)));
    }
    if (cols==80)
    {
        foreach(var id in new[]{"T01","T02","T03","T04","T05","T06","T07","T08","T09"})
            Test(id,center);
        Test("T10",new(cols-16,3,16,5));
        Test("T11",new(8,rows-4,18,4));
        Test("T12",center,10);
        Test("T13",center,100);
        Test("T14",center,10);
        Test("T15",center);
        Test("T16",center);
        Test("T17",new(8,4,24,7));
        Test("T18",center);
        Test("T19",new(9,4,24,7));
        Test("T20",new(0,1,16,3));
        Test("T23",center);
        Test("T25",center);
        foreach(var id in new[]{"T21","T22","T24","T26","T27","T28"})
            results.Add(new(id,"SKIPPED","Not implemented in the initial probe; requires independent state/invalidation or graphics check"));
    }
    else Test("T01",center);
    SaveEvidence();
    if (!results.Any(r=>r.Id=="T01" && r.Status=="PASS")) throw new IOException("Basic ASCII restore not proven; benchmark skipped");
    Reset("T06");
    // Benchmark both transports, parser, rectangle extraction/encoding, and actual PTY restore.
    foreach(var transport in new[]{"socket","kitten"})
    {
        string Read() => transport=="socket"?client.Read():client.Cli();
        int count=transport=="socket"?100:20;
        Progress($"START benchmark {transport} ({count} samples)");
        for(int i=-3;i<count;i++)
        {
            CheckBudget();
            if(i%10==0) { Progress($"benchmark {transport} {i}/{count}"); SaveEvidence(); }
            var sw=Stopwatch.StartNew();
            var raw=Read(); var read=sw.Elapsed.TotalMilliseconds;
            var reference=client.Read();
            if(raw!=reference && raw!=reference+"\n") throw new IOException($"{transport} output differs from direct response");
            sw.Restart(); var parsed=Screen.Parse(reference,cols,rows); var parse=sw.Elapsed.TotalMilliseconds;
            var region=i%2==0?center:new Region(2,2,Math.Min(60,cols-2),Math.Min(14,rows-2));
            sw.Restart(); var restore=parsed.Restore(region); var extract=sw.Elapsed.TotalMilliseconds;
            Write(Pos(region.Y,region.X)+E+"0m"+new string('#',region.W)); Sync();
            sw.Restart(); Write(restore); Sync(); var apply=sw.Elapsed.TotalMilliseconds;
            if(parsed.Difference(Screen.Parse(client.Read(),cols,rows),null)!=0)
                throw new IOException("Benchmark restoration did not restore cells");
            if(i>=0) perf.Add(new(transport,region.W,region.H,read,parse,extract,apply,read+parse+extract+apply,Encoding.UTF8.GetByteCount(raw),Encoding.UTF8.GetByteCount(restore)));
        }
    }
    exit=results.Any(r=>r.Status=="ERROR" || (r.Id is not ("T17" or "T18" or "T19" or "T20" or "T23" or "T25") && r.Status is ("FAIL" or "UNSUPPORTED")))?1:0;
}
catch(Exception e)
{
    results.Add(new("INFRA","ERROR",e.ToString()));
}
finally
{
    SaveEvidence();
    Progress($"Finished: exit={exit}");
    File.WriteAllText(Path.Combine(output,"exit-code.tmp"),exit.ToString());
    File.Move(Path.Combine(output,"exit-code.tmp"),Path.Combine(output,"exit-code"),true);
}
return exit;

void SaveEvidence()
{
    File.WriteAllText(Path.Combine(output,"results.json"),JsonSerializer.Serialize(results,new JsonSerializerOptions{WriteIndented=true}));
    var csv=new List<string>{"transport,width,height,read_ms,parse_ms,extract_ms,restore_ms,cycle_ms,received_bytes,sent_bytes"};
    csv.AddRange(perf.Select(p=>FormattableString.Invariant($"{p.Transport},{p.Width},{p.Height},{p.Read},{p.Parse},{p.Extract},{p.Apply},{p.Cycle},{p.Received},{p.Sent}")));
    File.WriteAllLines(Path.Combine(output,"performance.csv"),csv);
    var report=new StringBuilder($"# Kitty Capture/Restore {cols}×{rows}\n\n| Test | Status | Detail |\n|---|---|---|\n");
    foreach(var r in results) report.AppendLine($"| {r.Id} | {r.Status} | {r.Detail.Replace("|","/").Replace("\n"," ")} |");
    report.AppendLine("\n| Transport | Popup | Metric | n | Median ms | P95 ms | Max ms |\n|---|---|---|---:|---:|---:|---:|");
    foreach(var g in perf.GroupBy(p=>(p.Transport,p.Width,p.Height)))
    foreach(var metric in new (string Name,Func<Sample,double> Select)[]{("read",p=>p.Read),("parse",p=>p.Parse),("extract",p=>p.Extract),("restore",p=>p.Apply),("cycle",p=>p.Cycle)})
    {
        var v=g.Select(metric.Select).Order().ToArray();
        report.AppendLine(FormattableString.Invariant($"| {g.Key.Transport} | {g.Key.Width}x{g.Key.Height} | {metric.Name} | {v.Length} | {v[(v.Length-1)/2]:F2} | {v[(int)Math.Ceiling(v.Length*.95)-1]:F2} | {v[^1]:F2} |"));
    }
    File.WriteAllText(Path.Combine(output,"report.md"),report.ToString());
}

static void Write(string s){Console.Write(s);Console.Out.Flush();}
static string Pos(int y,int x)=>$"\u001b[{y+1};{x+1}H";
static void Run(string file,string[] args,bool allowDifference=false)
{
    var psi=new ProcessStartInfo(file){UseShellExecute=false};
    foreach(var a in args) psi.ArgumentList.Add(a);
    using var p=Process.Start(psi)!;
    if(!p.WaitForExit(10000)){p.Kill(true);throw new IOException(file+" timed out");}
    if(p.ExitCode!=0 && !(allowDifference && p.ExitCode==1))throw new IOException(file+" exit="+p.ExitCode);
}
record Result(string Id,string Status,string Detail);
record Sample(string Transport,int Width,int Height,double Read,double Parse,double Extract,double Apply,double Cycle,int Received,int Sent);
record struct Region(int X,int Y,int W,int H);

static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd { public int Fd; public short Events; public short Revents; }
    [DllImport("libc", SetLastError=true)] public static extern int poll(ref PollFd fds, uint count, int timeout);
    [DllImport("libc", SetLastError=true)] public static extern nint read(int fd, byte[] buffer, nuint count);
}
