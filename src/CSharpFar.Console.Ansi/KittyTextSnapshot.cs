using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace CSharpFar.Console.Ansi;

internal readonly record struct KittyRegion(int X, int Y, int W, int H);

internal sealed record KittySnapshotCell(string Text,string Style,bool Continuation=false,string Link="",bool Implicit=false);
internal sealed class KittyTextSnapshot
{
    const string E="\u001b[";
    static readonly Regex CursorPattern=new(@"\x1b\[\?25[hl]\x1b\[\d+;\d+H(?:\x1b\[\?12[hl]|\x1b\[[1-6] q)\z");
    static readonly Regex Token=new(@"\x1b\[[0-9;:]*m|\x1b\]8;[^\x07\x1b]*(?:\x07|\x1b\\)|\r\n|\r|\n|\x1b|[^\x1b\r\n]+");
    public string Cursor {get;}
    public int Columns => cells.GetLength(1);
    public int Rows => cells.GetLength(0);
    private bool[] Wrap {get;}
    readonly KittySnapshotCell[,] cells;
    KittyTextSnapshot(KittySnapshotCell[,] cells,string cursor,bool[] wrap){this.cells=cells;Cursor=cursor;Wrap=wrap;}
    public static KittyTextSnapshot Parse(string raw,int cols,int rows)
    {
        if (cols <= 0 || rows <= 0 || (long)cols * rows > 1_000_000)
            throw new NotSupportedException("Unsupported snapshot size");
        var match=CursorPattern.Match(raw);
        if(!match.Success)throw new NotSupportedException("Missing or unsupported Kitty cursor serialization");
        var cursorPosition = Regex.Match(match.Value, @"\x1b\[(\d+);(\d+)H");
        if (!int.TryParse(cursorPosition.Groups[1].Value, out int cursorRow) ||
            !int.TryParse(cursorPosition.Groups[2].Value, out int cursorCol) ||
            cursorRow < 1 || cursorRow > rows || cursorCol < 1 || cursorCol > cols)
            throw new NotSupportedException("Invalid snapshot cursor");
        var body=raw[..match.Index];
        var cells=new KittySnapshotCell[rows,cols];
        var wrap=new bool[rows];
        for(int y=0;y<rows;y++)for(int x=0;x<cols;x++)cells[y,x]=new(" ","",Implicit:true);
        int row=0,col=0;
        var style=new SortedDictionary<int,string>();
        string link="";
        foreach(Match token in Token.Matches(body))
        {
            var t=token.Value;
            // Kitty 0.49.2 emits CR after every physical row, LF only after a hard break.
            if(t is "\r" or "\r\n" or "\n")
            {
                if(row>=rows)throw new NotSupportedException("More physical rows than expected");
                // Last physical row has no following row from which to infer wrapping.
                wrap[row]=t=="\r" && row<rows-1;
                row++;col=0;style.Clear();continue;
            }
            if(t.StartsWith("\u001b]8;"))
            {
                var payload=t[4..(t.EndsWith('\a')?^1:^2)];
                var sep=payload.IndexOf(';');
                if(sep<0)throw new NotSupportedException("Malformed OSC 8 hyperlink");
                if (payload.Any(char.IsControl))
                    throw new NotSupportedException("Unsafe hyperlink payload");
                link=sep==payload.Length-1?"":payload;
                continue;
            }
            if(t.StartsWith(E)){Sgr(t[2..^1],style);continue;}
            if(t=="\u001b")throw new NotSupportedException("Non-SGR escape (e.g. OSC hyperlink or sizing protocol)");
            var runes=t.EnumerateRunes().ToArray();
            for(int i=0;i<runes.Length;i++)
            {
                var rune=runes[i];
                if(row>=rows)throw new NotSupportedException("More physical rows than expected");
                var category=Rune.GetUnicodeCategory(rune);
                if(category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark)
                {
                    int prev=col-1;
                    if(prev>=0 && cells[row,prev].Continuation)prev--;
                    if(prev<0)throw new NotSupportedException("Combining character without base");
                    if(rune.Value==0xFE0E) throw new NotSupportedException("Text variation selector");
                    if(rune.Value==0xFE0F && BaseRuneWidth(cells[row,prev].Text)!=2)
                        throw new NotSupportedException("Emoji variation selector can change display width");
                    cells[row,prev]=cells[row,prev] with {Text=cells[row,prev].Text+rune.ToString()};
                    continue;
                }
                if(rune.Value is >=0x1F3FB and <=0x1F3FF)
                {
                    int prev=col-1;
                    if(prev>=0 && cells[row,prev].Continuation)prev--;
                    if(prev<0 || BaseRuneWidth(cells[row,prev].Text)!=2)
                        throw new NotSupportedException("Emoji modifier without a known wide base");
                    cells[row,prev]=cells[row,prev] with {Text=cells[row,prev].Text+rune.ToString()};
                    continue;
                }
                if(category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.OtherNotAssigned ||
                    rune.Value is 0xFFFD or 0xFE0E or >=0x1160 and <=0x11FF)
                    throw new NotSupportedException("Unsupported control/format character");
                string attr=string.Join(';',style.Values);
                if(IsRegionalIndicator(rune.Value) && i+1<runes.Length && IsRegionalIndicator(runes[i+1].Value))
                {
                    if(col+2>cols)throw new NotSupportedException("Regional-indicator pair exceeds viewport");
                    string flag=rune.ToString()+runes[++i].ToString();
                    cells[row,col++]=new(flag,attr,Link:link);
                    cells[row,col++]=new("",attr,true,link);
                    continue;
                }
                int width=Width(rune.Value);
                if(col+width>cols)throw new NotSupportedException("Serialized row exceeds viewport");
                cells[row,col++]=new(rune.ToString(),attr,Link:link);
                if(width==2)cells[row,col++]=new("",attr,true,link);
            }
        }
        return new(cells,match.Value,wrap);
    }
    static bool IsRegionalIndicator(int c)=>c is >=0x1F1E6 and <=0x1F1FF;
    static int BaseRuneWidth(string text)
    {
        if(text.Length==0)return 0;
        Rune.DecodeFromUtf16(text.AsSpan(),out Rune rune,out _);
        return Width(rune.Value);
    }
    static int Width(int c)=>c!=0x303F && (c is >=0x1100 and <=0x115F or 0x2329 or 0x232A or
        >=0x2E80 and <=0xA4CF or >=0xAC00 and <=0xD7A3 or >=0xF900 and <=0xFAFF or
        >=0xFE10 and <=0xFE19 or >=0xFE30 and <=0xFE6F or >=0xFF00 and <=0xFF60 or
        >=0xFFE0 and <=0xFFE6 or >=0x1F300 and <=0x1FAFF or >=0x20000 and <=0x3FFFD)?2:1;
    static void Sgr(string s,SortedDictionary<int,string> state)
    {
        var parts=s.Split(';');
        for(int i=0;i<parts.Length;i++)
        {
            string p=parts[i]; var sub=p.Split(':');
            int n=p==""?0:int.Parse(sub[0]);
            if (sub.Length > 1 && n is not (38 or 48 or 58 or 4))
                throw new NotSupportedException("Unsupported SGR parameters");
            if (n == 4 && sub.Length > 1 && (sub.Length != 2 || sub[1] is not ("0" or "1" or "2" or "3" or "4" or "5")))
                throw new NotSupportedException("Unsupported underline style");
            if(n==0){state.Clear();continue;}
            if(n is 38 or 48 or 58)
            {
                if(sub.Length==1)
                {
                    if (i + 1 >= parts.Length)
                        throw new NotSupportedException("Incomplete extended color");
                    int count=parts[i+1]=="5"?2:parts[i+1]=="2"?4:throw new NotSupportedException("Unknown extended color");
                    if (i + count >= parts.Length)
                        throw new NotSupportedException("Incomplete extended color");
                    p=string.Join(':',parts.Skip(i).Take(count+1));i+=count;
                }
                // Normalize optional empty color-space field in truecolor.
                p=p.Replace(":2::",":2:");
                string[] color = p.Split(':');
                if (!((color.Length == 3 && color[1] == "5") || (color.Length == 5 && color[1] == "2")) ||
                    color.Skip(2).Any(component => !byte.TryParse(component, NumberStyles.None, CultureInfo.InvariantCulture, out _)))
                    throw new NotSupportedException("Invalid extended color");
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
    public KittyRegion Expand(KittyRegion r)
    {
        ValidateRegion(r);
        int left=r.X,right=r.X+r.W;
        bool changed;
        do
        {
            changed=false;
            for(int y=r.Y;y<r.Y+r.H;y++)
            {
                if(left>0 && cells[y,left].Continuation){left--;changed=true;}
                if(right<cells.GetLength(1) && cells[y,right].Continuation){right++;changed=true;}
            }
        }while(changed);
        return new(left,r.Y,right-left,r.H);
    }
    private void ValidateRegion(KittyRegion r)
    {
        if (r.X < 0 || r.Y < 0 || r.W <= 0 || r.H <= 0 ||
            (long)r.X + r.W > cells.GetLength(1) || (long)r.Y + r.H > cells.GetLength(0))
            throw new ArgumentOutOfRangeException(nameof(r));
    }

    public bool Safe(KittyRegion r)
    {
        ValidateRegion(r);
        if (CursorAtRightEdge)
            return false;
        // Conservative first implementation: do not touch wrapped rows or their continuation.
        for (int y = r.Y; y < r.Y + r.H; y++)
            if (Wrap[y] || (y > 0 && Wrap[y - 1]))
                return false;
        for(int y=r.Y;y<r.Y+r.H;y++)
        {
            if(cells[y,r.X].Continuation)return false;
            if(r.X+r.W<cells.GetLength(1)&&cells[y,r.X+r.W].Continuation)return false;
        }
        return true;
    }
    public string Restore(KittyRegion r, string? cursor = null)
    {
        if(!Safe(r))throw new NotSupportedException("Snapshot cannot be safely restored");
        const string closeLink="\u001b]8;;\u001b\\";
        var s=new StringBuilder(E+"?7l"+closeLink);
        string activeLink="";
        for(int y=r.Y;y<r.Y+r.H;y++)
        {
            s.Append(E).Append(y+1).Append(';').Append(r.X+1).Append('H');
            string? last=null;
            for(int x=r.X;x<r.X+r.W;x++)
            {
                var c=cells[y,x];
                if(c.Continuation)continue;
                if(c.Style!=last){s.Append(E).Append("0m");if(c.Style!="")s.Append(E).Append(c.Style).Append('m');last=c.Style;}
                if(c.Link!=activeLink)
                {
                    s.Append(closeLink);
                    if(c.Link!="")s.Append("\u001b]8;").Append(c.Link).Append("\u001b\\");
                    activeLink=c.Link;
                }
                if(c.Implicit)
                {
                    int end=x+1;
                    while(end<r.X+r.W && cells[y,end]==c)end++;
                    s.Append(E).Append(end-x).Append('X'); // erase to implicit blank, not an explicit space
                    x=end-1;
                    if(end<r.X+r.W)s.Append(E).Append(y+1).Append(';').Append(end+1).Append('H');
                }
                else s.Append(c.Text);
            }
        }
        if(activeLink!="")s.Append(closeLink);
        return s.Append(E+"0m"+E+"?7h").Append(cursor ?? Cursor).ToString();
    }
    // Experimental visual serialization for an already active alternate buffer.
    // Never use this frame to write back to the main screen. Wrapped rows are
    // displayed as physical rows; their original line lineage is not recreated.
    internal string BuildAlternateVisualFrame()
    {
        var frame = new StringBuilder(E + "?7l" + E + "0m" + E + "2J");
        for (int y = 0; y < cells.GetLength(0); y++)
        {
            frame.Append(E).Append(y + 1).Append(";1H");
            string? last = null;
            for (int x = 0; x < cells.GetLength(1); x++)
            {
                var cell = cells[y, x];
                if (cell.Continuation)
                    continue;
                if (cell.Style != last)
                {
                    frame.Append(E).Append("0m");
                    if (cell.Style.Length != 0)
                        frame.Append(E).Append(cell.Style).Append('m');
                    last = cell.Style;
                }
                // Hyperlink targets and captured cursor controls are deliberately
                // not emitted. Text and normalized SGR were validated by Parse.
                frame.Append(cell.Implicit ? " " : cell.Text);
            }
        }
        return frame.Append(E + "0m" + E + "?7h" + E + "1;1H").ToString();
    }

    public int Difference(KittyTextSnapshot other,KittyRegion? r,bool outside=false, KittyRegion? except=null)
    {
        if (cells.GetLength(0) != other.cells.GetLength(0) || cells.GetLength(1) != other.cells.GetLength(1))
            throw new ArgumentException("Incompatible snapshot dimensions", nameof(other));
        if (r.HasValue) ValidateRegion(r.Value);
        int count=0;
        for(int y=0;y<cells.GetLength(0);y++)for(int x=0;x<cells.GetLength(1);x++)
        {
            bool inside=r is null || (x>=r.Value.X && x<r.Value.X+r.Value.W && y>=r.Value.Y && y<r.Value.Y+r.Value.H);
            bool excluded = except is { } e && x >= e.X && x < e.X + e.W && y >= e.Y && y < e.Y + e.H;
            if(!excluded && inside!=outside && cells[y,x]!=other.cells[y,x])count++;
        }
        return count;
    }
    internal bool MatchesRestoredRegion(KittyTextSnapshot beforeRestore, KittyTextSnapshot restored, KittyRegion region)
    {
        if (beforeRestore.Cursor != restored.Cursor || Difference(restored, region) != 0 ||
            beforeRestore.Difference(restored, region, outside: true) != 0)
            return false;
        for (int y = 0; y < Wrap.Length; y++)
        {
            bool affected = y >= region.Y && y < region.Y + region.H;
            if (restored.Wrap[y] != (affected ? Wrap[y] : beforeRestore.Wrap[y]))
                return false;
        }
        return true;
    }

    internal bool SamePhysicalContent(KittyTextSnapshot other)
    {
        if (cells.GetLength(0) != other.cells.GetLength(0) || cells.GetLength(1) != other.cells.GetLength(1))
            return false;
        return Cursor == other.Cursor && Wrap.AsSpan().SequenceEqual(other.Wrap) &&
            Difference(other, null) == 0;
    }

    // Alternate visual copies intentionally drop Kitty hyperlink targets and
    // do not preserve which blank cells were implicit. Text, physical cell
    // widths, and normalized SGR must still match exactly.
    internal bool SameVisualCells(KittyTextSnapshot other)
    {
        if (Rows != other.Rows || Columns != other.Columns)
            return false;
        for (int y = 0; y < Rows; y++)
            for (int x = 0; x < Columns; x++)
            {
                var a = cells[y, x];
                var b = other.cells[y, x];
                if (a.Text != b.Text || a.Style != b.Style || a.Continuation != b.Continuation)
                    return false;
            }
        return true;
    }

    public bool CursorAtRightEdge => int.Parse(Regex.Match(Cursor,@"\x1b\[\d+;(\d+)H").Groups[1].Value)>=cells.GetLength(1);
}
