using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

sealed class Remote(string path,string window)
{
    const string Prefix="\u001bP@kitty-cmd", End="\u001b\\";
    public RequestMetrics LastRequestMetrics { get; private set; } = new(0,0,0,0,0,0,0);
    public double LastCliMilliseconds { get; private set; }
    string Request(string cmd,object payload,bool noResponse=false)
    {
        var connectWatch=Stopwatch.StartNew();
        using var s=new Socket(AddressFamily.Unix,SocketType.Stream,ProtocolType.Unspecified);
        s.ReceiveTimeout=1500; s.SendTimeout=1500;
        s.Connect(new UnixDomainSocketEndPoint(path));
        double connectMs=connectWatch.Elapsed.TotalMilliseconds;
        var request=Encoding.UTF8.GetBytes(Prefix+JsonSerializer.Serialize(new{cmd,version=new[]{0,49,2},no_response=noResponse,payload})+End);
        var sendWatch=Stopwatch.StartNew();
        for(int sent=0;sent<request.Length;) sent+=s.Send(request.AsSpan(sent));
        double sendMs=sendWatch.Elapsed.TotalMilliseconds;
        if(noResponse)
        {
            LastRequestMetrics=new(connectMs,sendMs,0,0,request.Length,0,0);
            return "";
        }
        using var ms=new MemoryStream();
        var responseWatch=Stopwatch.StartNew();
        var b=new byte[16384];
        while(true)
        {
            int n=s.Receive(b);
            if(n==0)throw new IOException("Incomplete kitty response");
            ms.Write(b,0,n);
            if(ms.Length>16_000_000)throw new IOException("Oversized kitty response");
            var bytes=ms.GetBuffer();
            if(ms.Length<2 || bytes[ms.Length-2]!=27 || bytes[ms.Length-1]!=92) continue;
            double responseMs=responseWatch.Elapsed.TotalMilliseconds;
            var response=Encoding.UTF8.GetString(bytes,0,(int)ms.Length);
            if(!response.StartsWith(Prefix)||!response.EndsWith(End))throw new IOException("Unexpected remote framing");
            var jsonWatch=Stopwatch.StartNew();
            using var json=JsonDocument.Parse(response[Prefix.Length..^End.Length]);
            if(!json.RootElement.GetProperty("ok").GetBoolean())throw new IOException(json.RootElement.ToString());
            string dataValue=json.RootElement.TryGetProperty("data",out var data) && data.ValueKind==JsonValueKind.String ? data.GetString()! : "";
            LastRequestMetrics=new(connectMs,sendMs,responseMs,jsonWatch.Elapsed.TotalMilliseconds,request.Length,(int)ms.Length,Encoding.UTF8.GetByteCount(dataValue));
            return dataValue;
        }
    }
    public void Resize(int cols,int rows)=>Request("resize-os-window",new{match="id:"+window,action="resize",unit="cells",width=cols,height=rows,incremental=false});
    public void Scroll(string where)=>Request("scroll-window",new{match="id:"+window,amount=new object?[]{where,null}});
    public string Read(string extent="screen")=>Request("get-text",new{match="id:"+window,extent,ansi=true,cursor=true,wrap_markers=true});
    public string LaunchProbe(string type,string marker)
    {
        string command=$"printf '\\033[2J\\033[H{marker}'; sleep 5";
        return Request("launch",new
        {
            match="id:"+window,
            type,
            window_title="SPIKE_SECONDARY",
            tab_title="SPIKE_SECONDARY_TAB",
            keep_focus=true,
            args=new[]{"/bin/sh","-c",command}
        });
    }
    public string ReadWindow(string id)=>Request("get-text",new{match="id:"+id,extent="screen",ansi=true,cursor=true,wrap_markers=true});
    public void Screenshot(string path)=>Request("screenshot",new{match="id:"+window,output_path=path},noResponse:true);
    public IReadOnlyList<string> WindowIds()
    {
        using var json=JsonDocument.Parse(Request("ls",new{}));
        var ids=new List<string>();
        foreach(var os in json.RootElement.EnumerateArray())
        foreach(var tab in os.GetProperty("tabs").EnumerateArray())
        foreach(var item in tab.GetProperty("windows").EnumerateArray())
            ids.Add(item.GetProperty("id").ToString());
        return ids;
    }
    public void CloseWindow(string id)=>Request("close-window",new{match="id:"+id});
    public string PlatformWindowId()
    {
        using var json=JsonDocument.Parse(Request("ls",new{}));
        foreach(var os in json.RootElement.EnumerateArray())
        foreach(var tab in os.GetProperty("tabs").EnumerateArray())
        foreach(var w in tab.GetProperty("windows").EnumerateArray())
            if(w.GetProperty("id").ToString()==window)
                return "0x"+os.GetProperty("platform_window_id").GetUInt64().ToString("x");
        throw new IOException("X11 window missing");
    }
    public (int Cols,int Rows) Size()
    {
        using var json=JsonDocument.Parse(Request("ls",new{}));
        foreach(var os in json.RootElement.EnumerateArray())
        foreach(var tab in os.GetProperty("tabs").EnumerateArray())
        foreach(var w in tab.GetProperty("windows").EnumerateArray())
            if(w.GetProperty("id").ToString()==window)
                return (w.GetProperty("columns").GetInt32(),w.GetProperty("lines").GetInt32());
        throw new IOException("Test window missing");
    }
    public string Cli()
    {
        var watch=Stopwatch.StartNew();
        var psi=new ProcessStartInfo("kitten"){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var a in new[]{"@","--to","unix:"+path,"get-text","--match","id:"+window,"--extent","screen","--ansi","--add-wrap-markers","--add-cursor"})psi.ArgumentList.Add(a);
        using var p=Process.Start(psi)!;
        var stdout=p.StandardOutput.ReadToEndAsync(); var stderr=p.StandardError.ReadToEndAsync();
        if(!p.WaitForExit(3000)){p.Kill(true);throw new IOException("kitten timed out");}
        if(p.ExitCode!=0)throw new IOException(stderr.GetAwaiter().GetResult());
        string result=stdout.GetAwaiter().GetResult();
        LastCliMilliseconds=watch.Elapsed.TotalMilliseconds;
        return result;
    }
}

record RequestMetrics(double ConnectMs,double SendMs,double ResponseMs,double JsonMs,int BytesSent,int BytesReceived,int PayloadBytes);
