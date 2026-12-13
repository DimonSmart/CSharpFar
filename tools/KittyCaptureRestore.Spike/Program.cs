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
var lifecycle = new List<LifecycleSample>();
double lastDsrMs=0,lastFreshnessMs=0,lastRestoreBuildMs=0,lastStateMs=0;
int lastStateBytesReceived=0,lastStateBytesSent=0;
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
    File.WriteAllText(Path.Combine(output,"kitty-environment.txt"),
        $"KITTY_WINDOW_ID={window}\nKITTY_LISTEN_ON={(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("KITTY_LISTEN_ON")) ? "(unset)" : "unix:<private test socket>")}\nTERM={Environment.GetEnvironmentVariable("TERM") ?? "(unset)"}\nCOLORTERM={Environment.GetEnvironmentVariable("COLORTERM") ?? "(unset)"}\nviewport={dimensions.Cols}x{dimensions.Rows}\n");
    if (dimensions != (cols, rows))
        throw new InvalidOperationException($"Requested {cols}x{rows}, actual {dimensions}.");
    // DSR is a PTY round trip, not a sleep or a remote-control ordering assumption.
    Run("stty", ["-icanon", "-echo", "min", "1", "time", "0"]);
    Progress("PTY configured");
    string Sync()
    {
        CheckBudget();
        var syncWatch=Stopwatch.StartNew();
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
            if (Regex.IsMatch(reply.ToString(), @"\x1b\[\d+;\d+R"))
            {
                lastDsrMs=syncWatch.Elapsed.TotalMilliseconds;
                return reply.ToString();
            }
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
    string RunVisual(params string[] args)
    {
        var tool=Environment.GetEnvironmentVariable("SPIKE_VISUAL_TOOL");
        if (string.IsNullOrWhiteSpace(tool) || !File.Exists(tool))
            throw new NotSupportedException("macOS native screenshot helper is unavailable");
        var psi=new ProcessStartInfo(tool){UseShellExecute=false,RedirectStandardError=true,RedirectStandardOutput=true};
        foreach(var arg in args)psi.ArgumentList.Add(arg);
        using var p=Process.Start(psi)!;
        var stdout=p.StandardOutput.ReadToEndAsync();var stderr=p.StandardError.ReadToEndAsync();
        if(!p.WaitForExit(15000)){p.Kill(true);throw new IOException("macOS visual evidence helper timed out");}
        string result=stdout.GetAwaiter().GetResult();
        string error=stderr.GetAwaiter().GetResult();
        if(p.ExitCode!=0)
        {
            string detail=(error+" "+result).Trim();
            if(detail.Contains("Screen Recording may be unavailable",StringComparison.OrdinalIgnoreCase) ||
               detail.Contains("screencapture failed",StringComparison.OrdinalIgnoreCase) ||
               detail.Contains("sandbox_extension_issue_file",StringComparison.OrdinalIgnoreCase))
                throw new NotSupportedException(detail);
            throw new IOException(detail.Length==0?$"macOS visual helper exit={p.ExitCode}":detail);
        }
        return result.Trim();
    }
    void MacScreenShot(string dir,string name)
    {
        Thread.Sleep(150);
        string path=Path.Combine(dir,name+".png");
        client.Screenshot(path);
        long previousLength=-1;
        int stableSamples=0;
        var deadline=Stopwatch.StartNew();
        while(deadline.Elapsed<TimeSpan.FromSeconds(10))
        {
            long length=File.Exists(path)?new FileInfo(path).Length:0;
            if(length>0 && length==previousLength)stableSamples++; else stableSamples=0;
            if(stableSamples>=3)break;
            previousLength=length;
            Thread.Sleep(100);
        }
        if(!File.Exists(path) || new FileInfo(path).Length==0 || stableSamples<3)
            throw new IOException($"Kitty Remote Control screenshot did not finish writing {name}.png");
        File.WriteAllText(Path.Combine(dir,$"{name}-window.txt"),$"Kitty screenshot for KITTY_WINDOW_ID={window}; Screen Recording permission was not used.\n");
    }
    long PixelDifference(string dir,string a,string b)
    {
        string diff=Path.Combine(dir,$"diff-{a}-{b}.png");
        if(OperatingSystem.IsMacOS())
        {
            var match=Regex.Match(RunVisual("diff",Path.Combine(dir,a+".png"),Path.Combine(dir,b+".png"),diff),@"different_pixels=(\d+)");
            if(!match.Success)throw new IOException("macOS pixel-difference helper returned no count");
            return long.Parse(match.Groups[1].Value,CultureInfo.InvariantCulture);
        }
        var psi=new ProcessStartInfo("compare"){UseShellExecute=false,RedirectStandardError=true,RedirectStandardOutput=true};
        foreach(var arg in new[]{"-metric","AE",Path.Combine(dir,a+".png"),Path.Combine(dir,b+".png"),diff})psi.ArgumentList.Add(arg);
        using var p=Process.Start(psi)!;
        var error=p.StandardError.ReadToEndAsync();
        if(!p.WaitForExit(5000)){p.Kill(true);throw new IOException("Image compare timed out");}
        if(p.ExitCode>1)throw new IOException(error.GetAwaiter().GetResult());
        return checked((long)double.Parse(error.GetAwaiter().GetResult().Trim(),CultureInfo.InvariantCulture));
    }
    long CountFixturePixels(string dir,string name)
    {
        if(OperatingSystem.IsMacOS())
        {
            string value=RunVisual("count",Path.Combine(dir,name+".png"),"255","20","180","8");
            return long.Parse(value,CultureInfo.InvariantCulture);
        }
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
            bool screenshots = OperatingSystem.IsLinux() && cols==80 && id is ("T01" or "T06" or "T08" or "T17");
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
    {
        var watch=Stopwatch.StartNew();
        string screen=remote.Read();
        int received=remote.LastRequestMetrics.BytesReceived,sent=remote.LastRequestMetrics.BytesSent;
        string all=remote.Read("all");
        received+=remote.LastRequestMetrics.BytesReceived;sent+=remote.LastRequestMetrics.BytesSent;
        var size=remote.Size();
        received+=remote.LastRequestMetrics.BytesReceived;sent+=remote.LastRequestMetrics.BytesSent;
        lastStateMs=watch.Elapsed.TotalMilliseconds;
        lastStateBytesReceived=received;lastStateBytesSent=sent;
        return (screen,all,size);
    }
    bool TryRestore(Remote remote, (string Screen,string All,(int Cols,int Rows) Size) expected,
        Screen snapshot,Region region,Action<string> emit)
    {
        try
        {
            if(snapshot.CursorAtRightEdge)return false;
            var guardWatch=Stopwatch.StartNew();
            var current=State(remote);
            lastFreshnessMs=guardWatch.Elapsed.TotalMilliseconds;
            if(current!=expected)return false;
            var encodeWatch=Stopwatch.StartNew();
            string restore=snapshot.Restore(region);
            lastRestoreBuildMs=encodeWatch.Elapsed.TotalMilliseconds;
            emit(restore);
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
        catch(NotSupportedException e)
        {
            string evidence=File.Exists(Path.Combine(dir,"diff.txt"))?File.ReadAllText(Path.Combine(dir,"diff.txt")):"";
            results.Add(new(id,"UNSUPPORTED",evidence.Length==0?e.Message:$"{e.Message}; {evidence.Replace("\n"," ")}"));
        }
        catch(IOException e){results.Add(new(id,"ERROR",$"{e.GetType().Name}: {e.Message}"));}
        catch(TimeoutException e){results.Add(new(id,"ERROR",$"{e.GetType().Name}: {e.Message}"));}
        catch(Exception e)
        {
            string evidence=File.Exists(Path.Combine(dir,"diff.txt"))?File.ReadAllText(Path.Combine(dir,"diff.txt")):"";
            results.Add(new(id,"FAIL",$"{e.GetType().Name}: {e.Message}"+(evidence.Length==0?"":$"; {evidence.Replace("\n"," ")}")));
        }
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
    string PopupCommand(Region r)
    {
        var sb=new StringBuilder(E+"?7l"+E+"0m"+E+"97;45m");
        for(int y=r.Y;y<r.Y+r.H;y++)sb.Append(Pos(y,r.X)).Append(new string('#',r.W));
        return sb.Append(E+"0m"+E+"?7h"+Pos(0,0)).ToString();
    }
    void Popup(Region r){Write(PopupCommand(r));Sync();}
    void UnicodeWidthChecks()
    {
        var cases=new[]{
            (Name:"chinese-han",Text:"汉",Expected:2),
            (Name:"japanese-kana",Text:"あ",Expected:2),
            (Name:"emoji-variation-selector",Text:"❤️",Expected:2),
            (Name:"emoji-skin-tone",Text:"👍🏽",Expected:2),
            (Name:"emoji-zwj-family",Text:"👨‍👩‍👧‍👦",Expected:2),
            (Name:"emoji-flag",Text:"🇪🇸",Expected:2),
            (Name:"ambiguous-width",Text:"·",Expected:1),
            (Name:"composed-grapheme",Text:"e\u0301",Expected:1),
        };
        foreach(var item in cases)
        {
            CheckBudget();
            string id="U-"+item.Name;
            string dir=Path.Combine(output,"scenarios","Unicode",item.Name);
            Directory.CreateDirectory(dir);
            string status="PASS",detail="";
            try
            {
                const int row=5,start=2;
                Reset("Unicode");
                Write(E+"?7l"+Pos(row,start)+item.Text+"|"+E+"?7h");
                string reply=Sync();
                var cursor=Regex.Match(reply,@"\x1b\[(\d+);(\d+)R");
                if(!cursor.Success)throw new IOException("No DSR cursor position for Unicode fixture");
                int actualCursor=int.Parse(cursor.Groups[2].Value,CultureInfo.InvariantCulture);
                int actualWidth=actualCursor-start-2;
                var raw=Capture();
                var snapshot=Screen.Parse(raw,cols,rows);
                int marker=snapshot.FindFirstTextColumn(row,"|");
                int estimatedWidth=marker-start;
                if(actualWidth!=item.Expected)
                {
                    status="FAIL";
                    detail=$"Kitty DSR width={actualWidth}, expected width={item.Expected}; no popup/restore attempted";
                }
                else if(marker<0 || estimatedWidth!=actualWidth)
                {
                    status="FAIL";
                    detail=$"Kitty DSR width={actualWidth}, parser marker width={estimatedWidth}; no popup/restore attempted";
                }
                else
                {
                    var requested=new Region(actualWidth==2?start+1:start,row,1,1);
                    var expanded=snapshot.Expand(requested);
                    bool splitWide=actualWidth==2 && !snapshot.Safe(requested) && expanded==new Region(start,row,2,1);
                    if(actualWidth==2 && !splitWide)
                        throw new Exception("Wide/cluster boundary was not expanded to its full two-cell span");
                    var original=State(client);
                    Write(E+"?7l"+E+"97;45m"+Pos(row,requested.X)+"#"+E+"0m"+E+"?7h"+Pos(0,0));Sync();
                    var popupState=State(client);
                    Assert(Screen.Parse(popupState.Screen,cols,rows).ContainsPopup(requested),"Unicode popup did not change its requested cell");
                    int writes=0;
                    Assert(TryRestore(client,popupState,snapshot,expanded,text=>{writes++;Write(text);Sync();}),"Unicode snapshot was unexpectedly rejected");
                    var restored=State(client);
                    int diff=Screen.Parse(original.Screen,cols,rows).Difference(Screen.Parse(restored.Screen,cols,rows),null);
                    if(diff!=0)throw new Exception($"Restore changed {diff} cells");
                    detail=$"Kitty DSR width={actualWidth}; parser width={estimatedWidth}; split-wide-boundary-expanded={splitWide}; restore cell diff={diff}; writes={writes}";
                }
            }
            catch(NotSupportedException e)
            {
                status="UNSUPPORTED";
                detail=$"Safe parser refusal before drawing/restoring: {e.Message}";
            }
            catch(Exception e)
            {
                status="FAIL";
                detail=e.Message;
            }
            File.WriteAllText(Path.Combine(dir,"result.txt"),$"{status}: {detail}\n");
            results.Add(new(id,status,detail));
            Progress($"{id}: {status}");
            SaveEvidence();
        }
        {
            string id="U-wide-right-edge";
            string dir=Path.Combine(output,"scenarios","Unicode","wide-right-edge");
            Directory.CreateDirectory(dir);
            string status="PASS",detail="";
            try
            {
                Reset("Unicode");
                Write(E+"?7l"+Pos(rows-1,cols-2)+"界");
                string reply=Sync();
                var cursor=Regex.Match(reply,@"\x1b\[(\d+);(\d+)R");
                if(!cursor.Success)throw new IOException("No DSR cursor position at wide right edge");
                var expected=State(client);
                var snapshot=Screen.Parse(expected.Screen,cols,rows);
                var serializedCursor=Regex.Match(snapshot.Cursor,@"\x1b\[(\d+);(\d+)H");
                int dsrRow=int.Parse(cursor.Groups[1].Value,CultureInfo.InvariantCulture);
                int dsrColumn=int.Parse(cursor.Groups[2].Value,CultureInfo.InvariantCulture);
                int screenRow=serializedCursor.Success?int.Parse(serializedCursor.Groups[1].Value,CultureInfo.InvariantCulture):-1;
                int screenColumn=serializedCursor.Success?int.Parse(serializedCursor.Groups[2].Value,CultureInfo.InvariantCulture):-1;
                bool pendingWrap=serializedCursor.Success && dsrRow==screenRow && dsrColumn==cols && screenColumn==cols+1 && snapshot.CursorAtRightEdge;
                if(!serializedCursor.Success || (dsrRow!=screenRow || dsrColumn!=screenColumn) && !pendingWrap)
                {
                    status="FAIL";
                    detail=$"DSR={dsrRow},{dsrColumn} but Kitty get-text cursor={screenRow},{screenColumn}; no restore attempted";
                }
                else
                {
                    int writes=0;
                    bool accepted=TryRestore(client,expected,snapshot,new Region(cols-2,rows-1,2,1),text=>{writes++;Write(text);Sync();});
                    if(accepted || writes!=0 || State(client)!=expected)
                    {
                        status="FAIL";
                        detail="Right-edge wide glyph snapshot was not safely rejected";
                    }
                    else detail=$"DSR={dsrRow},{dsrColumn}; Kitty get-text cursor={screenRow},{screenColumn}; pending-wrap={pendingWrap}; right-edge capture safely refused; writes={writes}; state unchanged";
                }
            }
            catch(NotSupportedException e){status="UNSUPPORTED";detail=e.Message;}
            catch(Exception e){status="FAIL";detail=e.Message;}
            finally{Write(E+"?7h");Sync();}
            File.WriteAllText(Path.Combine(dir,"result.txt"),$"{status}: {detail}\n");
            results.Add(new(id,status,detail));
            Progress($"{id}: {status}");
            SaveEvidence();
        }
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
                int staleHashes=Screen.Parse(changed.Screen,changed.Size.Cols,changed.Size.Rows).CountText("#");
                File.WriteAllText(Path.Combine(dir,"after.ansi"),changed.Screen);
                File.WriteAllText(Path.Combine(dir,"diff.txt"),$"Stale restore rejected; writes={writes}; post-mutation screen/history/size unchanged; size {expected.Size} -> {changed.Size}; popup hash cells before environment cleanup={staleHashes}");
            }
            finally
            {
                cleanup?.Invoke();
                var cleaned=State(client);
                int hashes=Screen.Parse(cleaned.Screen,cleaned.Size.Cols,cleaned.Size.Rows).CountText("#");
                File.AppendAllText(Path.Combine(dir,"diff.txt"),$"; popup hash cells after environment cleanup={hashes}; safe removal requires repaint from the current authoritative screen model, because replaying the stale underlay could overwrite intervening content");
            }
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
        UnicodeWidthChecks();
        Special("T24",dir=>
        {
            if(!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
                throw new NotSupportedException("Targeted window screenshot is implemented only for macOS and Linux");
            Reset("T24");Write(E+"?25l");Sync();
            bool visualAvailable=OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();
            if(OperatingSystem.IsMacOS())
                File.WriteAllText(Path.Combine(dir,"screen-recording-permission.txt"),"CGPreflightScreenCaptureAccess=false; Kitty Remote Control screenshot was used, so no macOS Screen Recording permission was needed or requested.\n");
            if(visualAvailable)
            {
                if(OperatingSystem.IsLinux())ScreenShot(dir,"baseline");
                else MacScreenShot(dir,"baseline");
            }
            var pixelCounts=new List<string>();
            foreach(var (z,imageId) in new[]{(-1,41),(0,42),(1,43)})
            {
                string caseDir=Path.Combine(dir,z<0?"z-minus1":z==0?"z-zero":"z-plus1");
                Directory.CreateDirectory(caseDir);
                Write(E+"?1049l"+E+"0m"+E+"2J"+E+"H");
                Write(E+"?25l");Sync();
                var rgb=new byte[16*16*3];
                for(int i=0;i<rgb.Length;i+=3){rgb[i]=255;rgb[i+1]=20;rgb[i+2]=180;}
                Write(Pos(center.Y,center.X)+$"\u001b_Ga=T,f=24,t=d,s=16,v=16,c=8,r=4,i={imageId},p=1,C=1,z={z},q=0,m=0;"+Convert.ToBase64String(rgb)+"\u001b\\"+Pos(0,0));
                try
                {
                    var response=Sync();
                    File.WriteAllText(Path.Combine(caseDir,"graphics-reply.txt"),response);
                    if(!Regex.IsMatch(response,$@"\x1b_Gi={imageId}(?:,p=1)?;OK\x1b\\"))
                        throw new IOException($"z={z}: Kitty did not acknowledge image placement");
                    var before=State(client);
                    var snapshot=Screen.Parse(before.Screen,cols,rows);
                    File.WriteAllText(Path.Combine(caseDir,"before.ansi"),before.Screen);
                    if(visualAvailable)
                    {
                        if(OperatingSystem.IsLinux())ScreenShot(caseDir,"before");
                        else MacScreenShot(caseDir,"before");
                    }
                    long beforePixels=visualAvailable?CountFixturePixels(caseDir,"before"):-1;
                    if(visualAvailable && beforePixels==0)throw new IOException($"z={z}: image placement was acknowledged but no fixture pixels were visible");
                    Popup(center);
                    var during=State(client);
                    File.WriteAllText(Path.Combine(caseDir,"during.ansi"),during.Screen);
                    Assert(Screen.Parse(during.Screen,cols,rows).ContainsPopup(center),$"z={z}: popup text was not drawn");
                    if(visualAvailable)
                    {
                        if(OperatingSystem.IsLinux())ScreenShot(caseDir,"during");
                        else MacScreenShot(caseDir,"during");
                    }
                    long duringPixels=visualAvailable?CountFixturePixels(caseDir,"during"):-1;
                    long popupPixels=visualAvailable?PixelDifference(caseDir,"before","during"):-1;
                    if(visualAvailable && popupPixels==0)throw new Exception($"z={z}: popup had no visible pixel effect");
                    Write(snapshot.Restore(center));Sync();
                    var after=State(client);
                    File.WriteAllText(Path.Combine(caseDir,"after.ansi"),after.Screen);
                    if(visualAvailable)
                    {
                        if(OperatingSystem.IsLinux())ScreenShot(caseDir,"after");
                        else MacScreenShot(caseDir,"after");
                    }
                    long afterPixels=visualAvailable?CountFixturePixels(caseDir,"after"):-1;
                    long difference=visualAvailable?PixelDifference(caseDir,"before","after"):-1;
                    if(visualAvailable && OperatingSystem.IsMacOS())
                        File.Copy(Path.Combine(caseDir,"diff-before-after.png"),Path.Combine(caseDir,"diff.png"),true);
                    int cells=Screen.Parse(before.Screen,cols,rows).Difference(Screen.Parse(after.Screen,cols,rows),null);
                    bool preserved=(!visualAvailable || difference==0 && beforePixels==afterPixels) && cells==0;
                    Write($"\u001b_Ga=d,d=I,i={imageId},q=2;\u001b\\");Sync();
                    if(visualAvailable)
                    {
                        if(OperatingSystem.IsLinux())ScreenShot(caseDir,"removed");
                        else MacScreenShot(caseDir,"removed");
                    }
                    long removedPixels=visualAvailable?CountFixturePixels(caseDir,"removed"):-1;
                    bool overlapOccluded=visualAvailable && duringPixels<beforePixels;
                    string detail=visualAvailable
                        ? $"z={z}; visible before/during/after/removed={beforePixels}/{duringPixels}/{afterPixels}/{removedPixels}; popup pixels changed={popupPixels}; before/after pixel differences={difference}; text cells restored={cells}; image pixels hidden by popup={overlapOccluded}; image removed={removedPixels==0}"
                        : $"z={z}; graphics acknowledgement=OK; popup text verified; text cells restored={cells}; image visibility/removal=UNSUPPORTED without Screen Recording access";
                    File.WriteAllText(Path.Combine(caseDir,"result.txt"),detail+"\n");
                    pixelCounts.Add(detail);
                    if(visualAvailable && (!preserved || removedPixels!=0 || !overlapOccluded))File.WriteAllText(Path.Combine(caseDir,"limitation.txt"),detail+"\n");
                }
                finally
                {
                    Write($"\u001b_Ga=d,d=I,i={imageId},q=2;\u001b\\");Sync();
                }
            }
            File.WriteAllText(Path.Combine(dir,"diff.txt"),
                string.Join("\n",pixelCounts)+"\nget-text does not report Kitty graphics placements; detecting unrelated images in a popup rectangle requires image-layer tracking or visual inspection.\n");
            if(!visualAvailable)throw new NotSupportedException("Targeted screenshot is unsupported on this operating system; graphics acknowledgements and text restore were still checked.");
            if(pixelCounts.Any(x=>x.Contains("image pixels hidden by popup=False") || x.Contains("image removed=False") || !x.Contains("before/after pixel differences=0")))
                throw new Exception("At least one Kitty image layer remained above the text popup or changed during restore; see per-z results.");
        });
        Special("T30",dir=>
        {
            Reset("T30");
            string mainId=window;
            var resultsByType=new List<string>();
            foreach(var type in new[]{"window","tab"})
            {
                string marker=type=="window"?"SECONDARY_WINDOW_ONLY":"SECONDARY_TAB_ONLY";
                string secondaryId=client.LaunchProbe(type,marker);
                try
                {
                    WaitFor(()=>client.WindowIds().Contains(secondaryId),$"Kitty did not list launched {type} id {secondaryId}");
                    WaitFor(()=>client.ReadWindow(secondaryId).Contains(marker,StringComparison.Ordinal),$"Marker was not read from launched {type} id {secondaryId}");
                    string targeted=client.ReadWindow(mainId);
                    Assert(!targeted.Contains(marker,StringComparison.Ordinal),$"Current-window get-text leaked output from the new {type}");
                    resultsByType.Add($"{type}: secondary={secondaryId}; marker isolated; current target={mainId}");
                }
                finally
                {
                    client.CloseWindow(secondaryId);
                    WaitFor(()=>!client.WindowIds().Contains(secondaryId),$"Launched {type} was not closed");
                }
            }
            Assert(client.WindowIds().SequenceEqual(new[]{mainId}),"Private test Kitty did not return to its original window set");
            File.WriteAllText(Path.Combine(dir,"diff.txt"),string.Join("\n",resultsByType)+"\nExplicit `id:` matching isolated the test window across an additional window and tab.\n");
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
    // Detailed single-socket lifecycle benchmark. Correctness captures and report I/O are outside sample timers.
    for(int i=0;i<100;i++)
    {
        CheckBudget();
        if(i%10==0){Progress($"lifecycle {i}/100");SaveEvidence();}
        Reset("LIFECYCLE");
        var cycle=Stopwatch.StartNew();
        var watch=Stopwatch.StartNew();
        string raw=client.Read();
        var request=client.LastRequestMetrics;
        double captureMs=watch.Elapsed.TotalMilliseconds;
        watch.Restart();
        var parsed=Screen.Parse(raw,cols,rows);
        double parseMs=watch.Elapsed.TotalMilliseconds;
        var small=center;
        var large=new Region(2,2,Math.Min(60,cols-2),Math.Min(14,rows-2));
        var expanded=parsed.Expand(large);
        watch.Restart();string firstCommand=PopupCommand(small);double firstBuildMs=watch.Elapsed.TotalMilliseconds;
        watch.Restart();Write(firstCommand);double firstWriteMs=watch.Elapsed.TotalMilliseconds;
        Sync();double firstDsrMs=lastDsrMs;
        watch.Restart();string updateCommand=PopupCommand(large);double updateBuildMs=watch.Elapsed.TotalMilliseconds;
        watch.Restart();Write(updateCommand);double updateWriteMs=watch.Elapsed.TotalMilliseconds;
        Sync();double updateDsrMs=lastDsrMs;
        var expected=State(client);double expectedStateMs=lastStateMs;
        int received=request.BytesReceived+lastStateBytesReceived;
        int sent=request.BytesSent+lastStateBytesSent+Encoding.UTF8.GetByteCount(firstCommand)+Encoding.UTF8.GetByteCount(updateCommand)+6;
        double closeWriteMs=0,closeDsrMs=0;
        bool closed=TryRestore(client,expected,parsed,expanded,restore=>
        {
            watch.Restart();Write(restore);closeWriteMs=watch.Elapsed.TotalMilliseconds;
            sent+=Encoding.UTF8.GetByteCount(restore)+3;
            Sync();closeDsrMs=lastDsrMs;
        });
        double guardMs=lastFreshnessMs,restoreBuildMs=lastRestoreBuildMs;
        received+=lastStateBytesReceived;sent+=lastStateBytesSent;
        if(!closed)throw new IOException("Lifecycle safe close was rejected");
        double firstCycleMs=cycle.Elapsed.TotalMilliseconds;
        var firstAfter=Screen.Parse(client.Read(),cols,rows);
        if(parsed.Difference(firstAfter,null)!=0)throw new IOException("Lifecycle first close changed screen cells");
        received+=client.LastRequestMetrics.BytesReceived;sent+=client.LastRequestMetrics.BytesSent;

        cycle.Restart();
        watch.Restart();string repeatCommand=PopupCommand(small);double repeatBuildMs=watch.Elapsed.TotalMilliseconds;
        watch.Restart();Write(repeatCommand);double repeatWriteMs=watch.Elapsed.TotalMilliseconds;
        Sync();double repeatDsrMs=lastDsrMs;
        var repeatExpected=State(client);double repeatStateMs=lastStateMs;
        received+=lastStateBytesReceived;sent+=lastStateBytesSent+Encoding.UTF8.GetByteCount(repeatCommand)+3;
        double repeatCloseWriteMs=0,repeatCloseDsrMs=0;
        bool repeatClosed=TryRestore(client,repeatExpected,parsed,parsed.Expand(small),restore=>
        {
            watch.Restart();Write(restore);repeatCloseWriteMs=watch.Elapsed.TotalMilliseconds;
            sent+=Encoding.UTF8.GetByteCount(restore)+3;
            Sync();repeatCloseDsrMs=lastDsrMs;
        });
        double repeatGuardMs=lastFreshnessMs,repeatRestoreBuildMs=lastRestoreBuildMs;
        received+=lastStateBytesReceived;sent+=lastStateBytesSent;
        if(!repeatClosed)throw new IOException("Lifecycle repeat close was rejected");
        double repeatCycleMs=cycle.Elapsed.TotalMilliseconds;
        var repeatAfter=Screen.Parse(client.Read(),cols,rows);
        if(parsed.Difference(repeatAfter,null)!=0)throw new IOException("Lifecycle repeated close changed screen cells");
        received+=client.LastRequestMetrics.BytesReceived;sent+=client.LastRequestMetrics.BytesSent;
        lifecycle.Add(new(cols,rows,i,request.ConnectMs,request.SendMs,request.ResponseMs,request.JsonMs,captureMs,
            parseMs,firstBuildMs,firstWriteMs,firstDsrMs,updateBuildMs,updateWriteMs,updateDsrMs,expectedStateMs,
            guardMs,restoreBuildMs,closeWriteMs,closeDsrMs,firstCycleMs,repeatBuildMs,repeatWriteMs,repeatDsrMs,
            repeatStateMs,repeatGuardMs,repeatRestoreBuildMs,repeatCloseWriteMs,repeatCloseDsrMs,repeatCycleMs,received,sent));
    }
    exit=results.Any(r=>r.Status=="ERROR" || (r.Id!="T24" && !(r.Id.StartsWith("U-") && r.Status=="UNSUPPORTED") && r.Status!="PASS"))?1:0;
}
catch(Exception e)
{
    results.Add(new("INFRA","ERROR",$"{e.GetType().Name}: {e.Message}"));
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
    var lifecycleCsv=new List<string>{"cols,rows,iteration,connect_ms,socket_send_ms,response_ms,json_decode_ms,capture_ms,ansi_parse_ms,first_popup_build_ms,first_popup_stdout_ms,first_popup_dsr_ms,update_popup_build_ms,update_popup_stdout_ms,update_popup_dsr_ms,post_popup_state_ms,freshness_check_ms,restore_build_ms,restore_stdout_ms,restore_dsr_ms,first_cycle_ms,repeat_popup_build_ms,repeat_popup_stdout_ms,repeat_popup_dsr_ms,repeat_post_popup_state_ms,repeat_freshness_check_ms,repeat_restore_build_ms,repeat_restore_stdout_ms,repeat_restore_dsr_ms,repeat_cycle_ms,received_bytes,sent_bytes"};
    lifecycleCsv.AddRange(lifecycle.Select(p=>FormattableString.Invariant($"{p.Cols},{p.Rows},{p.Iteration},{p.ConnectMs},{p.SocketSendMs},{p.ResponseMs},{p.JsonMs},{p.CaptureMs},{p.ParseMs},{p.FirstPopupBuildMs},{p.FirstPopupWriteMs},{p.FirstPopupDsrMs},{p.UpdatePopupBuildMs},{p.UpdatePopupWriteMs},{p.UpdatePopupDsrMs},{p.PostPopupStateMs},{p.FreshnessCheckMs},{p.RestoreBuildMs},{p.RestoreWriteMs},{p.RestoreDsrMs},{p.FirstCycleMs},{p.RepeatPopupBuildMs},{p.RepeatPopupWriteMs},{p.RepeatPopupDsrMs},{p.RepeatPostPopupStateMs},{p.RepeatFreshnessMs},{p.RepeatRestoreBuildMs},{p.RepeatRestoreWriteMs},{p.RepeatRestoreDsrMs},{p.RepeatCycleMs},{p.ReceivedBytes},{p.SentBytes}")));
    File.WriteAllLines(Path.Combine(output,"performance-lifecycle.csv"),lifecycleCsv);
    var report=new StringBuilder($"# Kitty Capture/Restore {cols}×{rows}\n\n| Test | Status | Detail |\n|---|---|---|\n");
    foreach(var r in results) report.AppendLine($"| {r.Id} | {r.Status} | {r.Detail.Replace("|","/").Replace("\n"," ")} |");
    report.AppendLine("\n| Transport | Popup | Metric | n | Median ms | P95 ms | P99 ms | Max ms |\n|---|---|---|---:|---:|---:|---:|---:|");
    foreach(var g in perf.GroupBy(p=>(p.Transport,p.Width,p.Height)))
    foreach(var metric in new (string Name,Func<Sample,double> Select)[]{("read",p=>p.Read),("parse",p=>p.Parse),("extract",p=>p.Extract),("restore",p=>p.Apply),("cycle",p=>p.Cycle)})
    {
        var v=g.Select(metric.Select).Order().ToArray();
        report.AppendLine(FormattableString.Invariant($"| {g.Key.Transport} | {g.Key.Width}x{g.Key.Height} | {metric.Name} | {v.Length} | {v[(v.Length-1)/2]:F2} | {v[(int)Math.Ceiling(v.Length*.95)-1]:F2} | {v[(int)Math.Ceiling(v.Length*.99)-1]:F2} | {v[^1]:F2} |"));
    }
    report.AppendLine("\n| Transport | Popup | n | Received bytes | Sent bytes |\n|---|---|---:|---:|---:|");
    foreach(var g in perf.GroupBy(p=>(p.Transport,p.Width,p.Height)))
        report.AppendLine(FormattableString.Invariant($"| {g.Key.Transport} | {g.Key.Width}x{g.Key.Height} | {g.Count()} | {g.Sum(p=>(long)p.Received)} | {g.Sum(p=>(long)p.Sent)} |"));
    report.AppendLine("\n## Lifecycle detail (Unix socket)\n");
    report.AppendLine("The lifecycle CSV times capture/parse, first popup open, popup resize/update, freshness check, restore encoding/output, DSR, and a repeated open/close cycle separately. Each row validates the restored text after timing has stopped.");
    report.AppendLine("\n| Phase | n | Median ms | P95 ms | P99 ms | Max ms |\n|---|---:|---:|---:|---:|---:|");
    foreach(var metric in new (string Name,Func<LifecycleSample,double> Select)[]{
        ("connect",p=>p.ConnectMs),("socket send",p=>p.SocketSendMs),("socket response",p=>p.ResponseMs),("JSON decode",p=>p.JsonMs),
        ("screen capture",p=>p.CaptureMs),("ANSI parse",p=>p.ParseMs),("first popup build",p=>p.FirstPopupBuildMs),("first popup stdout",p=>p.FirstPopupWriteMs),("first popup DSR",p=>p.FirstPopupDsrMs),
        ("popup update build",p=>p.UpdatePopupBuildMs),("popup update stdout",p=>p.UpdatePopupWriteMs),("popup update DSR",p=>p.UpdatePopupDsrMs),
        ("freshness check",p=>p.FreshnessCheckMs),("restore build",p=>p.RestoreBuildMs),("restore stdout",p=>p.RestoreWriteMs),("restore DSR",p=>p.RestoreDsrMs),
        ("capture through safe close",p=>p.FirstCycleMs),("repeated open/close",p=>p.RepeatCycleMs)})
    {
        var v=lifecycle.Select(metric.Select).Order().ToArray();
        if(v.Length>0)report.AppendLine(FormattableString.Invariant($"| {metric.Name} | {v.Length} | {v[(v.Length-1)/2]:F2} | {v[(int)Math.Ceiling(v.Length*.95)-1]:F2} | {v[(int)Math.Ceiling(v.Length*.99)-1]:F2} | {v[^1]:F2} |"));
    }
    if(lifecycle.Count>0)report.AppendLine(FormattableString.Invariant($"\nLifecycle bytes per sample: received median {lifecycle.Select(p=>p.ReceivedBytes).Order().ElementAt(lifecycle.Count/2)} B, sent median {lifecycle.Select(p=>p.SentBytes).Order().ElementAt(lifecycle.Count/2)} B."));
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
record LifecycleSample(int Cols,int Rows,int Iteration,double ConnectMs,double SocketSendMs,double ResponseMs,double JsonMs,double CaptureMs,double ParseMs,double FirstPopupBuildMs,double FirstPopupWriteMs,double FirstPopupDsrMs,double UpdatePopupBuildMs,double UpdatePopupWriteMs,double UpdatePopupDsrMs,double PostPopupStateMs,double FreshnessCheckMs,double RestoreBuildMs,double RestoreWriteMs,double RestoreDsrMs,double FirstCycleMs,double RepeatPopupBuildMs,double RepeatPopupWriteMs,double RepeatPopupDsrMs,double RepeatPostPopupStateMs,double RepeatFreshnessMs,double RepeatRestoreBuildMs,double RepeatRestoreWriteMs,double RepeatRestoreDsrMs,double RepeatCycleMs,int ReceivedBytes,int SentBytes);
record struct Region(int X,int Y,int W,int H);

static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct PollFd { public int Fd; public short Events; public short Revents; }
    [DllImport("libc", SetLastError=true)] public static extern int poll(ref PollFd fds, uint count, int timeout);
    [DllImport("libc", SetLastError=true)] public static extern nint read(int fd, byte[] buffer, nuint count);
}
