using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

sealed class Remote(string path,string window)
{
    const string Prefix="\u001bP@kitty-cmd", End="\u001b\\";
    string Request(string cmd,object payload)
    {
        using var s=new Socket(AddressFamily.Unix,SocketType.Stream,ProtocolType.Unspecified);
        s.ReceiveTimeout=1500; s.SendTimeout=1500;
        s.Connect(new UnixDomainSocketEndPoint(path));
        var request=Encoding.UTF8.GetBytes(Prefix+JsonSerializer.Serialize(new{cmd,version=new[]{0,49,2},payload})+End);
        for(int sent=0;sent<request.Length;) sent+=s.Send(request.AsSpan(sent));
        using var ms=new MemoryStream();
        var b=new byte[16384];
        while(true)
        {
            int n=s.Receive(b);
            if(n==0)throw new IOException("Incomplete kitty response");
            ms.Write(b,0,n);
            if(ms.Length>16_000_000)throw new IOException("Oversized kitty response");
            var bytes=ms.GetBuffer();
            if(ms.Length<2 || bytes[ms.Length-2]!=27 || bytes[ms.Length-1]!=92) continue;
            var response=Encoding.UTF8.GetString(bytes,0,(int)ms.Length);
            if(!response.StartsWith(Prefix)||!response.EndsWith(End))throw new IOException("Unexpected remote framing");
            using var json=JsonDocument.Parse(response[Prefix.Length..^End.Length]);
            if(!json.RootElement.GetProperty("ok").GetBoolean())throw new IOException(json.RootElement.ToString());
            return json.RootElement.TryGetProperty("data",out var data) && data.ValueKind==JsonValueKind.String ? data.GetString()! : "";
        }
    }
    public void Resize(int cols,int rows)=>Request("resize-os-window",new{match="id:"+window,action="resize",unit="cells",width=cols,height=rows,incremental=false});
    public void Scroll(string where)=>Request("scroll-window",new{match="id:"+window,amount=new object?[]{where,null}});
    public string Read(string extent="screen")=>Request("get-text",new{match="id:"+window,extent,ansi=true,cursor=true,wrap_markers=true});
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
        var psi=new ProcessStartInfo("kitten"){UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true};
        foreach(var a in new[]{"@","--to","unix:"+path,"get-text","--match","id:"+window,"--extent","screen","--ansi","--add-wrap-markers","--add-cursor"})psi.ArgumentList.Add(a);
        using var p=Process.Start(psi)!;
        var stdout=p.StandardOutput.ReadToEndAsync(); var stderr=p.StandardError.ReadToEndAsync();
        if(!p.WaitForExit(3000)){p.Kill(true);throw new IOException("kitten timed out");}
        if(p.ExitCode!=0)throw new IOException(stderr.GetAwaiter().GetResult());
        return stdout.GetAwaiter().GetResult();
    }
}
