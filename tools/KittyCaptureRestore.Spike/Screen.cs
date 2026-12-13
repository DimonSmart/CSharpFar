using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

sealed record Cell(string Text,string Style,bool Continuation=false);
sealed class Screen
{
    const string E="\u001b[";
    static readonly Regex CursorPattern=new(@"\x1b\[\?25[hl]\x1b\[\d+;\d+H(?:\x1b\[\?12[hl]|\x1b\[\d+ q)$");
    static readonly Regex Token=new(@"\x1b\[[0-9;:]*m|\r|\n|\x1b|[^\x1b\r\n]+");
    public string Cursor {get;}
    public bool[] Wrap {get;}
    readonly Cell[,] cells;
    Screen(Cell[,] cells,string cursor,bool[] wrap){this.cells=cells;Cursor=cursor;Wrap=wrap;}
    public static Screen Parse(string raw,int cols,int rows)
    {
        var match=CursorPattern.Match(raw);
        if(!match.Success)throw new NotSupportedException("Missing or unsupported Kitty cursor serialization");
        var body=raw[..match.Index];
        var cells=new Cell[rows,cols];
        var wrap=new bool[rows];
        for(int y=0;y<rows;y++)for(int x=0;x<cols;x++)cells[y,x]=new(" ","");
        int row=0,col=0;
        var style=new SortedDictionary<int,string>();
        foreach(Match token in Token.Matches(body))
        {
            var t=token.Value;
            if(t=="\r"){if(row<rows)wrap[row]=true;continue;}
            if(t=="\n"){row++;col=0;continue;}
            if(t.StartsWith(E)){Sgr(t[2..^1],style);continue;}
            if(t=="\u001b")throw new NotSupportedException("Non-SGR escape (e.g. OSC hyperlink or sizing protocol)");
            foreach(var rune in t.EnumerateRunes())
            {
                if(row>=rows)throw new NotSupportedException("More physical rows than expected");
                var category=Rune.GetUnicodeCategory(rune);
                if(category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark)
                {
                    int prev=col-1;
                    if(prev>=0 && cells[row,prev].Continuation)prev--;
                    if(prev<0)throw new NotSupportedException("Combining character without base");
                    cells[row,prev]=cells[row,prev] with {Text=cells[row,prev].Text+rune.ToString()};
                    continue;
                }
                if(category is UnicodeCategory.Control or UnicodeCategory.Format)
                    throw new NotSupportedException("Unsupported control/format character");
                int width=Width(rune.Value);
                if(col+width>cols)throw new NotSupportedException("Serialized row exceeds viewport");
                string attr=string.Join(';',style.Values);
                cells[row,col++]=new(rune.ToString(),attr);
                if(width==2)cells[row,col++]=new("",attr,true);
            }
        }
        return new(cells,match.Value,wrap);
    }
    static int Width(int c)=>c is >=0x4e00 and <=0x9fff or >=0x1f300 and <=0x1faff?2:1;
    static void Sgr(string s,SortedDictionary<int,string> state)
    {
        var parts=s.Split(';');
        for(int i=0;i<parts.Length;i++)
        {
            string p=parts[i]; var sub=p.Split(':');
            int n=p==""?0:int.Parse(sub[0]);
            if(n==0){state.Clear();continue;}
            if(n is 38 or 48 or 58)
            {
                if(sub.Length==1)
                {
                    int count=parts[i+1]=="5"?2:parts[i+1]=="2"?4:throw new NotSupportedException("Unknown extended color");
                    p=string.Join(':',parts.Skip(i).Take(count+1));i+=count;
                }
                // Normalize optional empty color-space field in truecolor.
                p=p.Replace(":2::",":2:");
                state[n]=p;continue;
            }
            if(n is >=30 and <=37 or >=90 and <=97){state[38]=p;continue;}
            if(n is >=40 and <=47 or >=100 and <=107){state[48]=p;continue;}
            if(n is 39 or 49 or 59){state.Remove(n-1);continue;}
            if(n==22){state.Remove(1);state.Remove(2);continue;}
            if(n is 23 or 24 or 25 or 27 or 28 or 29){state.Remove(n-20);continue;}
            if(n is 1 or 2 or 3 or 4 or 5 or 7 or 8 or 9){if(p=="4:0")state.Remove(4);else state[n]=p;continue;}
            throw new NotSupportedException("Unsupported SGR: "+p);
        }
    }
    public bool Safe(Region r)
    {
        for(int y=r.Y;y<r.Y+r.H;y++)
        {
            if(cells[y,r.X].Continuation)return false;
            if(r.X+r.W<cells.GetLength(1)&&cells[y,r.X+r.W].Continuation)return false;
        }
        return true;
    }
    public string Restore(Region r)
    {
        if(!Safe(r))throw new NotSupportedException("Wide character boundary");
        var s=new StringBuilder(E+"?7l");
        for(int y=r.Y;y<r.Y+r.H;y++)
        {
            s.Append(E).Append(y+1).Append(';').Append(r.X+1).Append('H');
            string? last=null;
            for(int x=r.X;x<r.X+r.W;x++)
            {
                var c=cells[y,x];
                if(c.Continuation)continue;
                if(c.Style!=last){s.Append(E).Append("0m");if(c.Style!="")s.Append(E).Append(c.Style).Append('m');last=c.Style;}
                s.Append(c.Text);
            }
        }
        return s.Append(E+"0m"+E+"?7h").Append(Cursor).ToString();
    }
    public int Difference(Screen other,Region? r,bool outside=false)
    {
        int count=0;
        for(int y=0;y<cells.GetLength(0);y++)for(int x=0;x<cells.GetLength(1);x++)
        {
            bool inside=r is null || (x>=r.Value.X && x<r.Value.X+r.Value.W && y>=r.Value.Y && y<r.Value.Y+r.Value.H);
            if(inside!=outside && cells[y,x]!=other.cells[y,x])count++;
        }
        return count;
    }
    public bool ContainsPopup(Region r)
    {
        for(int y=r.Y;y<r.Y+r.H;y++)for(int x=r.X;x<r.X+r.W;x++)
            if(cells[y,x].Text!="#")return false;
        return true;
    }
}
