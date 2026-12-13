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
    string Sync()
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
            if (Regex.IsMatch(reply.ToString(), @"\x1b\[\d+;\d+R")) return reply.ToString();
        }
        throw new IOException("No terminal DSR reply: " + reply);
    }
    void Reset(string id)
    {
        Write(E+"?1049l"+E+"0m"+E+"?7l"+E+"2J"+E+"3J"+E+"H");
        if (id is "T16" or "T22")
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
            Write(Pos(5,8)+"\u001b]8;id=spike-link;https://example.invalid\u001b\\LINK\u001b]8;;\u001b\\");
        Write(E+"0m"+E+"?7h"+E+"2 q"+E+"?25h"+Pos(1,3));
        Sync();
    }
    string Capture() => client.Read();
    var center = new Region(6,4,Math.Min(24,cols-6),Math.Min(7,rows-4));
    void ScreenShot(string dir,string name)
    {
        if (!OperatingSystem.IsLinux() || Environment.GetEnvironmentVariable("DISPLAY") is null) return;
        Thread.Sleep(150); // render settling only; DSR has already verified PTY processing
        Run("import", ["-window",client.PlatformWindowId(),Path.Combine(dir,name+".png")]);
    }
    long PixelDifference(string dir,string a,string b)
    {
        var psi=new ProcessStartInfo("compare"){UseShellExecute=false,RedirectStandardError=true,RedirectStandardOutput=true};
        foreach(var arg in new[]{"-metric","AE",Path.Combine(dir,a+".png"),Path.Combine(dir,b+".png"),Path.Combine(dir,$"diff-{a}-{b}.png")})psi.ArgumentList.Add(arg);
        using var p=Process.Start(psi)!;
        var error=p.StandardError.ReadToEndAsync();
        if(!p.WaitForExit(5000)){p.Kill(true);throw new IOException("Image compare timed out");}
        if(p.ExitCode>1)throw new IOException(error.GetAwaiter().GetResult());
        return checked((long)double.Parse(error.GetAwaiter().GetResult().Trim(),CultureInfo.InvariantCulture));
    }
    long CountFixturePixels(string dir,string name)
    {
        var psi=new ProcessStartInfo("convert"){UseShellExecute=false,RedirectStandardError=true,RedirectStandardOutput=true};
        foreach(var arg in new[]{Path.Combine(dir,name+".png"),"-depth","8","-format","%c","histogram:info:-"})psi.ArgumentList.Add(arg);
        using var p=Process.Start(psi)!;
        var stdout=p.StandardOutput.ReadToEndAsync();var stderr=p.StandardError.ReadToEndAsync();
        if(!p.WaitForExit(5000)){p.Kill(true);throw new IOException("Image histogram timed out");}
        if(p.ExitCode!=0)throw new IOException(stderr.GetAwaiter().GetResult());
        var histogram=stdout.GetAwaiter().GetResult();
        var match=Regex.Match(histogram,@"(?im)^\s*(\d+):[^\r\n]*#FF14B4(?:FF)?\b");
        return match.Success?long.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture):0;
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
                var expanded=snapshot.Expand(region);
                if(id=="T19" && expanded==region)throw new Exception("Fixture did not split a wide character");
                if(id=="T20" && !before.Wrap[1])throw new Exception("Fixture did not produce an automatic wrap");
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
                int inside=before.Difference(during,region), outside=before.Difference(during,expanded,true);
                if (inside==0 || outside!=0 || !during.ContainsPopup(region))
                    throw new Exception($"Popup verification failed: inside={inside}, outside={outside}");
                Write(snapshot.Restore(expanded)); Sync();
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
                bool historyEqual=History(historyBefore,beforeRaw)==History(historyAfter,afterRaw);
                if(id=="T16" && History(historyBefore,beforeRaw).Length==0)throw new Exception("Scrollback fixture empty");
                File.WriteAllText(Path.Combine(dir,"diff.txt"),$"requested={region}; expanded={expanded}; cell differences={diff}; cursor={before.Cursor==after.Cursor}; wrap={before.Wrap.SequenceEqual(after.Wrap)}; history={historyEqual}; raw={rawEqual}; during outside={outside}");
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
    string History(string all,string screen)
    {
        if(!all.EndsWith(screen,StringComparison.Ordinal))
            throw new NotSupportedException("Cannot isolate live screen from all-text response");
        return all[..^screen.Length];
    }

    // Validate the actual terminal state immediately before restoring; fail closed.
    // The full expected screen includes popup, cursor, wrap markers and hyperlink data.
    (string Screen,string All,(int Cols,int Rows) Size) State(Remote remote)
        => (remote.Read(),remote.Read("all"),remote.Size());
    bool TryRestore(Remote remote, (string Screen,string All,(int Cols,int Rows) Size) expected,
        Screen snapshot,Region region,Action<string> emit)
    {
        try
        {
            if(snapshot.CursorAtRightEdge || State(remote)!=expected)return false;
            emit(snapshot.Restore(region));
            return true;
        }
        catch(Exception e) when(e is IOException or SocketException or NotSupportedException)
        { return false; }
    }

    void Special(string id,Action<string> body)
    {
        CheckBudget();
        var dir=Path.Combine(output,"scenarios",id);
        Directory.CreateDirectory(dir);
        Progress("START "+id);
        try { body(dir); results.Add(new(id,"PASS",File.Exists(Path.Combine(dir,"diff.txt"))?File.ReadAllText(Path.Combine(dir,"diff.txt")):"Verified")); }
        catch(NotSupportedException e){results.Add(new(id,"UNSUPPORTED",e.Message));}
        catch(IOException e){results.Add(new(id,"ERROR",e.ToString()));}
        catch(TimeoutException e){results.Add(new(id,"ERROR",e.ToString()));}
        catch(Exception e){results.Add(new(id,"FAIL",e.ToString()));}
        finally{Progress($"{id}: {results.Last().Status}");SaveEvidence();}
    }
    void Assert(bool condition,string message){if(!condition)throw new Exception(message);}
    void WaitFor(Func<bool> predicate,string message)
    {
        var sw=Stopwatch.StartNew();
        while(sw.ElapsedMilliseconds<2500)
        {
            CheckBudget();
            if(predicate())return;
            Thread.Sleep(20);
        }
        throw new IOException(message);
    }
    void Popup(Region r)
    {
        var sb=new StringBuilder(E+"?7l"+E+"0m"+E+"97;45m");
        for(int y=r.Y;y<r.Y+r.H;y++)sb.Append(Pos(y,r.X)).Append(new string('#',r.W));
        Write(sb.Append(E+"0m"+E+"?7h"+Pos(0,0)).ToString());Sync();
    }
    void Invalidate(string id,Action change,Action? cleanup=null)
    {
        Special(id,dir=>
        {
            Reset(id);
            var original=State(client);
            var snapshot=Screen.Parse(original.Screen,cols,rows);
            File.WriteAllText(Path.Combine(dir,"before.ansi"),original.Screen);
            Popup(center);
            var expected=State(client);
            File.WriteAllText(Path.Combine(dir,"during.ansi"),expected.Screen);
            Assert(Screen.Parse(expected.Screen,cols,rows).ContainsPopup(center),"Popup not drawn");
            try
            {
                change();
                var changed=State(client);
                Assert(changed!=expected,"External mutation did not change observable state");
                int writes=0;
                Assert(!TryRestore(client,expected,snapshot,center,s=>{writes++;Write(s);Sync();}),"Stale snapshot was restored");
                Assert(writes==0 && State(client)==changed,"Rejected restore changed terminal state");
                File.WriteAllText(Path.Combine(dir,"after.ansi"),changed.Screen);
                File.WriteAllText(Path.Combine(dir,"diff.txt"),$"Stale restore rejected; writes={writes}; post-mutation screen/history/size unchanged; size {expected.Size} -> {changed.Size}");
            }
            finally{cleanup?.Invoke();}
        });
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
        Invalidate("T21",()=>
        {
            client.Resize(cols-5,rows-2);
            WaitFor(()=>client.Size()!=(cols,rows),"Real resize not observed");
            Sync();
        },()=>
        {
            client.Resize(cols,rows);
            WaitFor(()=>client.Size()==(cols,rows),"Could not restore original viewport");
            Sync();
        });
        Invalidate("T22",()=>
        {
            client.Scroll("start");
            WaitFor(()=>!Screen.Parse(Capture(),cols,rows).ContainsPopup(center),"Scrollback viewport did not move");
        },()=>{client.Scroll("end");Sync();});
        Invalidate("T22b",()=>{Write(Pos(rows-1,0)+"\r\nNEW OUTPUT");Sync();});
        Invalidate("T27",()=>{Write(Pos(center.Y,center.X)+"EXTERNAL");Sync();});
        Invalidate("T23b",()=>{Write(E+"?1049h"+E+"2J"+E+"H"+"OTHER BUFFER");Sync();},()=>{Write(E+"?1049l");Sync();});

        Special("T26",dir=>
        {
            Reset("T26");
            var before=State(client);
            var snapshot=Screen.Parse(before.Screen,cols,rows);
            var missing=new Remote(socket+".missing",window);
            // Real connection failure before drawing, and while a popup is active.
            bool refused=false;
            try{missing.Read();}catch(SocketException){refused=true;}
            Assert(refused && State(client)==before,"Unavailable capture not safely refused");
            Popup(center);
            var expected=State(client);
            int writes=0;
            Assert(!TryRestore(missing,expected,snapshot,center,_=>writes++),"Unavailable restore accepted");
            Assert(writes==0 && State(client)==expected,"Remote failure changed screen");
            // Live server rejects a nonexistent target; never fall back to another window.
            refused=false;
            try{new Remote(socket,"2147483647").Read();}catch(IOException){refused=true;}
            Assert(refused,"Live server did not reject invalid target");
            Assert(TryRestore(client,expected,snapshot,center,s=>{Write(s);Sync();}),"Valid restore rejected");
            Assert(State(client)==before,"Recovery did not restore original state");
            File.WriteAllText(Path.Combine(dir,"diff.txt"),"Missing socket and live invalid-target response rejected; no writes; recovery verified");
        });
        Special("T28",dir=>
        {
            void Prepare()
            {
                Reset("T28");
                Write(Pos(rows-1,cols-1)+"X");Sync();
            }
            Prepare();
            var before=State(client);
            Write("Z");Sync();
            var control=State(client);
            Assert(control.All!=before.All && control.Screen!=before.Screen,"Fixture did not change on next character");
            Prepare();
            var expected=State(client);
            Assert(expected==before,"Pending-wrap control fixture differs");
            var snapshot=Screen.Parse(expected.Screen,cols,rows);
            Assert(snapshot.CursorAtRightEdge,"Fixture cursor not at right edge");
            int writes=0;
            Assert(!TryRestore(client,expected,snapshot,center,_=>writes++),"Ambiguous pending wrap accepted");
            Assert(writes==0 && State(client)==expected,"Guard changed pending-wrap screen");
            Write("Z");Sync();
            Assert(State(client)==control,"Subsequent write differs from no-popup control");
            File.WriteAllText(Path.Combine(dir,"before.ansi"),before.Screen);
            File.WriteAllText(Path.Combine(dir,"after.ansi"),Capture());
            File.WriteAllText(Path.Combine(dir,"diff.txt"),"Safe refusal at right edge; subsequent bottom-right autowrap matches control");
        });
        Special("T24",dir=>
        {
            if(!OperatingSystem.IsLinux())throw new NotSupportedException("Independent X11 screenshot comparison requires Linux");
            Reset("T24");Write(E+"?25l");Sync();
            ScreenShot(dir,"baseline");
            // Draw a real Kitty RGB image on top of text, at the popup's position.
            var rgb=new byte[16*16*3];
            for(int i=0;i<rgb.Length;i+=3){rgb[i]=255;rgb[i+1]=20;rgb[i+2]=180;}
            Write(Pos(center.Y,center.X)+"\u001b_Ga=T,f=24,t=d,s=16,v=16,c=8,r=4,i=42,p=1,C=1,z=1,q=0,m=0;"+Convert.ToBase64String(rgb)+"\u001b\\"+Pos(0,0));
            try
            {
                var response=Sync();
                File.WriteAllText(Path.Combine(dir,"graphics-reply.txt"),response);
                if(!Regex.IsMatch(response,@"\x1b_Gi=42(?:,p=1)?;OK\x1b\\"))
                    throw new IOException("Graphics transmission/placement not acknowledged: "+response);
                long beforePixels=0;
                WaitFor(()=>
                {
                    ScreenShot(dir,"before");
                    beforePixels=CountFixturePixels(dir,"before");
                    return beforePixels>0;
                },"Graphics acknowledged but fixture not visible in targeted X11 window");
                if(CountFixturePixels(dir,"baseline")!=0)
                    throw new IOException("Fixture color already present in baseline");
                var before=State(client);
                var snapshot=Screen.Parse(before.Screen,cols,rows);
                Popup(center);Write(E+"?25l");Sync();ScreenShot(dir,"during");
                Assert(Screen.Parse(Capture(),cols,rows).ContainsPopup(center),"Popup not drawn into cells");
                var duringPixels=CountFixturePixels(dir,"during");
                Assert(PixelDifference(dir,"before","during")>0,"Popup not visibly different");
                Write(snapshot.Restore(center));Sync();ScreenShot(dir,"after");
                var afterPixels=CountFixturePixels(dir,"after");
                var diff=PixelDifference(dir,"before","after");
                File.WriteAllText(Path.Combine(dir,"diff.txt"),$"Image pixels before/during/after={beforePixels}/{duringPixels}/{afterPixels}; before/after pixel differences={diff}; image obscured by popup={duringPixels==0}");
                Assert(diff==0 && beforePixels==afterPixels,"Image or surrounding pixels changed after text restore");
                Assert(duringPixels==0,"Image remained visible above the text popup");
            }
            finally{Write("\u001b_Ga=d,d=I,i=42,q=2;\u001b\\");Sync();}
        });
    }
    else Test("T01",center);
    SaveEvidence();
    if (!results.Any(r=>r.Id=="T01" && r.Status=="PASS")) throw new IOException("Basic ASCII restore not proven; benchmark skipped");
    Reset("T06");
    // Benchmark both transports, parser, rectangle extraction/encoding, and actual PTY restore.
    foreach(var transport in new[]{"socket","kitten"})
    {
        string Read() => transport=="socket"?client.Read():client.Cli();
        int count=200; // 100 samples per popup size, for each transport
        Progress($"START benchmark {transport} ({count} samples)");
        for(int i=-3;i<count;i++)
        {
            CheckBudget();
            if(i%10==0) { Progress($"benchmark {transport} {i}/{count}"); SaveEvidence(); }
            var cycle=Stopwatch.StartNew();
            var sw=Stopwatch.StartNew();
            var raw=Read(); var read=sw.Elapsed.TotalMilliseconds;
            var reference=client.Read();
            if(raw!=reference && raw!=reference+"\n") throw new IOException($"{transport} output differs from direct response");
            sw.Restart(); var parsed=Screen.Parse(raw==reference?raw:raw[..^1],cols,rows); var parse=sw.Elapsed.TotalMilliseconds;
            var region=i%2==0?center:new Region(2,2,Math.Min(60,cols-2),Math.Min(14,rows-2));
            sw.Restart(); var restore=parsed.Restore(region); var extract=sw.Elapsed.TotalMilliseconds;
            Popup(region);
            sw.Restart(); Write(restore); Sync(); var apply=sw.Elapsed.TotalMilliseconds;
            var elapsed=cycle.Elapsed.TotalMilliseconds;
            if(parsed.Difference(Screen.Parse(client.Read(),cols,rows),null)!=0)
                throw new IOException("Benchmark restoration did not restore cells");
            if(i>=0) perf.Add(new(transport,region.W,region.H,read,parse,extract,apply,elapsed,Encoding.UTF8.GetByteCount(raw),Encoding.UTF8.GetByteCount(restore)));
        }
    }
    exit=results.Any(r=>r.Status=="ERROR" || (r.Id!="T24" && r.Status!="PASS"))?1:0;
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
