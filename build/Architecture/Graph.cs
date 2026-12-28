namespace Architecture;

// Keep one concrete source location per edge. A strongly connected component is
// reported once, with a real path through it and the other internal edges.
internal sealed class Graph
{
    readonly Dictionary<string,Dictionary<string,string>> edges = new(StringComparer.Ordinal);

    internal void Add(string from,string to,string evidence)
    {
        edges.TryAdd(from,new(StringComparer.Ordinal));
        edges.TryAdd(to,new(StringComparer.Ordinal));
        edges[from].TryAdd(to,evidence);
    }

    internal int FanOut(string type) => edges.TryGetValue(type,out var targets)?targets.Count:0;
    internal IEnumerable<(string From,string To,string Evidence)> Links =>
        edges.SelectMany(p=>p.Value.Select(q=>(p.Key,q.Key,q.Value)));

    internal IEnumerable<string> Cycles(string label)
    {
        var index=new Dictionary<string,int>();
        var low=new Dictionary<string,int>();
        var active=new HashSet<string>();
        var stack=new Stack<string>();
        var result=new List<string>();
        foreach(var v in edges.Keys.Order(StringComparer.Ordinal))
            if(!index.ContainsKey(v))Visit(v);
        return result;

        void Visit(string v)
        {
            low[v]=index[v]=index.Count;
            active.Add(v);
            stack.Push(v);
            foreach(var w in edges[v].Keys){
                if(!index.ContainsKey(w)){
                    Visit(w);
                    low[v]=Math.Min(low[v],low[w]);
                }else if(active.Contains(w))low[v]=Math.Min(low[v],index[w]);
            }
            if(index[v]!=low[v])return;
            var component=new HashSet<string>();
            string member;
            do{
                member=stack.Pop();
                active.Remove(member);
                component.Add(member);
            }while(member!=v);
            if(component.Count==1&&!edges[v].ContainsKey(v))return;
            var chain=new List<string>();
            var seen=new HashSet<string>();
            bool Close(string node){
                seen.Add(node);
                foreach(var (next,location) in edges[node]){
                    if(!component.Contains(next))continue;
                    chain.Add($"{node} -> {next} ({location})");
                    if(next==v||!seen.Contains(next)&&Close(next))return true;
                    chain.RemoveAt(chain.Count-1);
                }
                return false;
            }
            if(!Close(v))throw new InvalidOperationException("Missing SCC path");
            var rest=Links.Where(p=>component.Contains(p.From)&&component.Contains(p.To))
                .Select(p=>$"{p.From} -> {p.To} ({p.Evidence})").Except(chain);
            result.Add($"{label} cycle [{string.Join(", ",component.Order(StringComparer.Ordinal))}]\n  "+
                string.Join("\n  ",chain.Concat(rest.Select(s=>"also "+s))));
        }
    }
}
