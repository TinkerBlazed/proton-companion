using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ProtonCompanion;
internal record SieveRule(FilterEntry Entry,string Condition,string Actions,IReadOnlyList<string> Requires,string ActionKey);
internal record MergeCandidate(string Name,FilterEntry[] Members,string Draft,bool Enabled) {
    public string Summary=>$"{Name} | {Members.Length} -> 1 | positions {Members.First().Order}-{Members.Last().Order}";
}
internal record MergeReview(MergeCandidate[] Candidates,int Parsed,int Missing,int Unsupported,IReadOnlyDictionary<string,int> Reasons);
internal static class SieveMerge {
    // Deliberately narrow Sieve subset. Unknown constructs do not become merge candidates.
    private static readonly HashSet<string> Extensions=new(StringComparer.OrdinalIgnoreCase){"fileinto","imap4flags","envelope","copy"};
    private static readonly HashSet<string> PureTests=new(StringComparer.OrdinalIgnoreCase){"address","header","envelope","exists","size","true","false"};
    private static readonly HashSet<string> PureTags=new(StringComparer.OrdinalIgnoreCase){":is",":contains",":matches",":all",":localpart",":domain",":comparator",":over",":under"};
    private static readonly Regex Word=new(@"^[A-Za-z0-9_:\-;]+$",RegexOptions.CultureInvariant);
    internal static List<string> Lex(string s){
        List<string> tokens=[];
        int i=0;
        while(i<s.Length){
            if(char.IsWhiteSpace(s[i])){i++;continue;}
            if(s[i]=='#'){while(i<s.Length&&s[i]!='\n')i++;continue;}
            if(i+1<s.Length&&s[i]=='/'&&s[i+1]=='*'){int end=s.IndexOf("*/",i+2,StringComparison.Ordinal);if(end<0)throw new FormatException("unterminated comment");i=end+2;continue;}
            if(s[i]=='"'){int start=i++;bool closed=false;while(i<s.Length){char c=s[i++];if(c=='\\'){if(i>=s.Length)throw new FormatException("bad quoting");i++;continue;}if(c=='"'){closed=true;break;}}if(!closed)throw new FormatException("unterminated string");tokens.Add(s[start..i]);continue;}
            if("()[]{},;".Contains(s[i])){tokens.Add(s[i++].ToString());continue;}
            int at=i;while(i<s.Length&&!char.IsWhiteSpace(s[i])&&!"()[]{},;\"#".Contains(s[i])&&!(i+1<s.Length&&s[i]=='/'&&s[i+1]=='*'))i++;
            if(at==i||!Word.IsMatch(s[at..i]))throw new FormatException("unsupported token");
            tokens.Add(s[at..i]);
        }
        return tokens;
    }
    static bool IsString(string s)=>s.Length>=2&&s[0]=='"'&&s[^1]=='"';
    static string Canon(IEnumerable<string> t)=>string.Join(" ",t.Select(x=>IsString(x)?x:x.ToLowerInvariant()));
    static string StringValue(string t)=>IsString(t)?t[1..^1]:throw new FormatException("expected string");
    sealed class Cursor(List<string> tokens) {
        public int I;
        public bool End=>I>=tokens.Count;
        public string Peek=>End?"":tokens[I];
        public bool Accept(string s){if(!End&&Peek.Equals(s,StringComparison.OrdinalIgnoreCase)){I++;return true;}return false;}
        public void Need(string s){if(!Accept(s))throw new FormatException("unexpected grammar");}
        public string Take()=>!End?tokens[I++]:throw new FormatException("unexpected end");
        public List<string> Strings(){
            if(!Accept("["))return [StringValue(Take())];
            List<string> values=[StringValue(Take())];while(Accept(","))values.Add(StringValue(Take()));Need("]");return values;
        }
        public string[] Range(int start)=>tokens.Skip(start).Take(I-start).ToArray();
        public void Test(int depth=0){
            if(depth>24)throw new FormatException("test nesting limit");
            string cmd=Take().ToLowerInvariant();
            if(cmd=="not"){Test(depth+1);return;}
            if(cmd is "allof" or "anyof"){Need("(");Test(depth+1);while(Accept(","))Test(depth+1);Need(")");return;}
            if(!PureTests.Contains(cmd))throw new FormatException("unsupported test");
            if(cmd is "true" or "false")return;
            // Validate only known pure test signatures; do not allow arbitrary expressions or actions.
            while(Peek.StartsWith(":")){
                var tag=Take();if(!PureTags.Contains(tag))throw new FormatException("unsupported test tag");
                if(tag.Equals(":comparator",StringComparison.OrdinalIgnoreCase)){var cmp=StringValue(Take());if(cmp!="i;ascii-casemap"&&cmp!="i;octet")throw new FormatException("unsupported comparator");}
            }
            if(cmd=="size"){if(!Regex.IsMatch(Take(),@"^[0-9]+[KMGkmg]?$"))throw new FormatException("invalid size");return;}
            Strings();
            if(cmd!="exists")Strings();
        }
        public string[] Actions(){
            int start=I;int count=0;var files=new HashSet<string>(StringComparer.Ordinal);
            while(!Accept("}")){
                var action=Take().ToLowerInvariant();
                if(action=="fileinto"){if(Peek.StartsWith(":"))throw new FormatException("tagged fileinto not supported");files.Add(StringValue(Take()));}
                else if(action=="addflag"){if(Peek.StartsWith(":"))throw new FormatException("tagged addflag not supported");Strings();}
                else throw new FormatException("unsupported or non-idempotent action");
                Need(";");count++;
            }
            if(count==0||files.Count>1)throw new FormatException("ambiguous actions");
            return Range(start).SkipLast(1).ToArray();
        }
    }
    public static SieveRule? Parse(FilterEntry f,out string reason){
        reason="";
        if(string.IsNullOrWhiteSpace(f.Sieve)){reason="definition missing";return null;}
        try{
            var tok=Lex(f.Sieve);
            var c=new Cursor(tok);HashSet<string> req=new(StringComparer.OrdinalIgnoreCase);
            while(c.Accept("require")){foreach(var ext in c.Strings()){if(!Extensions.Contains(ext))throw new FormatException("unsupported extension");req.Add(ext);}c.Need(";");}
            c.Need("if");int start=c.I;c.Test();var condition=c.Range(start);c.Need("{");var acts=c.Actions();
            if(!c.End)throw new FormatException("multiple branches or extra statements");
            // Sieve does not permit fileinto/addflag without the corresponding extensions.
            if(acts.Any(x=>x.Equals("fileinto",StringComparison.OrdinalIgnoreCase))&&!req.Contains("fileinto"))throw new FormatException("missing fileinto extension");
            if(acts.Any(x=>x.Equals("addflag",StringComparison.OrdinalIgnoreCase))&&!req.Contains("imap4flags"))throw new FormatException("missing imap4flags extension");
            return new(f,Canon(condition),FormatActions(acts),req.OrderBy(x=>x,StringComparer.Ordinal).ToArray(),Canon(acts));
        }catch(FormatException ex){reason=ex.Message;return null;}
    }
    static string FormatActions(IEnumerable<string> a){
        var sb=new StringBuilder("    ");bool first=true;
        foreach(var t in a){if(t==";"){sb.Append(";\n    ");first=true;}else{if(!first)sb.Append(' ');sb.Append(t);first=false;}}
        return sb.ToString().TrimEnd();
    }
    static MergeCandidate Candidate(List<SieveRule> group){
        var entries=group.Select(x=>x.Entry).ToArray();
        var prefixes=entries.Select(x=>x.Name.Contains(':')?x.Name.Split(':',2)[0].Trim():"").Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        string name=prefixes.Length==1&&!string.IsNullOrWhiteSpace(prefixes[0])?prefixes[0]:"Combined filters";
        var req=group.SelectMany(x=>x.Requires).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x=>x,StringComparer.Ordinal).ToArray();
        string pre=req.Length>0?"require ["+string.Join(", ",req.Select(x=>"\""+x+"\""))+"];\n\n":"";
        string draft=pre+"if anyof (\n    "+string.Join(",\n    ",group.Select(x=>x.Condition).Distinct(StringComparer.Ordinal))+"\n) {\n"+group[0].Actions+"\n}\n";
        return new(name,entries,draft,entries[0].Enabled);
    }
    public static MergeReview Review(IEnumerable<FilterEntry> input){
        var ordered=input.OrderBy(f=>f.Order).ToArray();var candidates=new List<MergeCandidate>();var run=new List<SieveRule>();
        var reasons=new Dictionary<string,int>();int parsed=0,missing=0,unsupported=0;
        void Flush(){if(run.Count>=2)candidates.Add(Candidate(run));run.Clear();}
        foreach(var f in ordered){
            var rule=Parse(f,out var reason);
            if(rule==null){Flush();if(reason=="definition missing")missing++;else unsupported++;reasons[reason]=reasons.GetValueOrDefault(reason)+1;continue;}
            parsed++;
            if(run.Count>0&&(run[^1].Entry.Order+1!=f.Order||run[^1].Entry.Enabled!=f.Enabled||run[^1].ActionKey!=rule.ActionKey))Flush();
            run.Add(rule);
        }
        Flush();return new(candidates.ToArray(),parsed,missing,unsupported,reasons);
    }
    public static void Tests(){
        int count=0;
        void Check(bool x,string n){if(!x)throw new Exception(n);count++;}
        const string a="require [\"fileinto\", \"imap4flags\"];\n#comment\nif address :is \"from\" \"a@example.test\" { fileinto \"Newsletter\"; addflag \"\\\\Seen\"; }";
        const string b="require [\"imap4flags\", \"fileinto\"];\nif header :contains \"Subject\" \"b\" {fileinto \"Newsletter\"; addflag \"\\\\Seen\";}";
        FilterEntry F(int n,string s,bool enabled=true)=>new(n.ToString(),"Newsletter: "+n,enabled,n,s);
        var good=Review(new[]{F(1,a),F(2,b)});
        Check(good.Candidates.Length==1&&good.Candidates[0].Members.Length==2,"adjacent equal actions");
        Check(good.Candidates[0].Name=="Newsletter"&&good.Candidates[0].Draft.Contains("anyof"),"combined draft");
        Check(Parse(F(1,good.Candidates[0].Draft),out _)!=null,"generated draft parses");
        Check(Review(new[]{F(1,a),F(2,b,false)}).Candidates.Length==0,"different enabled state");
        Check(Review(new[]{F(1,a),F(3,b)}).Candidates.Length==0,"order gap");
        Check(Review(new[]{F(1,a),F(2,b.Replace("Newsletter","Receipts"))}).Candidates.Length==0,"different destination");
        Check(Review(new[]{F(1,a),F(2,b.Replace("addflag","removeflag"))}).Unsupported==1,"non-idempotent action");
        Check(Review(new[]{F(1,a),F(2,b.Replace("fileinto \"Newsletter\";","stop; fileinto \"Newsletter\";"))}).Unsupported==1,"stop blocked");
        Check(Review(new[]{F(1,a),F(2,b.Replace("fileinto \"Newsletter\";","redirect \"example@test\";"))}).Unsupported==1,"redirect blocked");
        Check(Review(new[]{F(1,a),F(2,b+" else { keep; }")}).Unsupported==1,"else blocked");
        Check(Review(new[]{F(1,a),F(2,b.Replace("header :contains","body :contains"))}).Unsupported==1,"unknown test");
        Check(Review(new[]{F(1,a),F(2,b.Replace("fileinto \"Newsletter\";","fileinto :copy \"Newsletter\";"))}).Unsupported==1,"tagged action blocked");
        Check(Review(new[]{F(1,a),new FilterEntry("2","Gap",true,2,null),F(3,b)}).Candidates.Length==0,"missing middle");
        Check(Review(new[]{F(1,a),F(2,b.Replace("b","b # literal").Replace("b # literalody","body"))}).Parsed>=1,"comment syntax no crash");
        Check(Review(new[]{F(1,a),F(2,a)}).Candidates[0].Draft.Split("address :is").Length==2,"duplicate conditions deduped");
        Check(Review(new[]{F(1,a),F(2,b),F(3,a)}).Candidates[0].Members.Length==3,"three rule run");
        Check(Parse(new("x","Misquoted",true,1,"require \"fileinto\"; if header :contains \"from\" \"oops { fileinto \"News\"; }"),out _)==null,"invalid quotes");
        Console.WriteLine($"{count} conservative Sieve merge checks passed.");
    }
}
