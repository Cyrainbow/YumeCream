using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Architecture;

// One compilation per production project, including its own linked files and
// generated WPF bindings. A test project's copy cannot add edges to production.
internal sealed class Analysis(string name,string[] symbols,string[] references,LanguageVersion language=LanguageVersion.Default)
{
    readonly List<SyntaxTree> trees=[];
    readonly HashSet<SyntaxTree> generated=[];
    readonly Graph types=new();
    readonly Graph moduleGraph=new();
    readonly Dictionary<string,string> modules=[];
    internal IEnumerable<string> Roles=>modules.Values;
    internal IEnumerable<(string From,string To)> ModuleEdges=>moduleGraph.Links.Select(e=>(e.From,e.To));
    readonly Dictionary<string,int> sizes=[];
    readonly List<(string Kind,int Value,string Where)> signals=[];
    readonly Dictionary<string,string> statements=new(StringComparer.Ordinal);

    public void Add(string path,string code,bool generatedSource=false)
    {
        var tree=CSharpSyntaxTree.ParseText(code,new CSharpParseOptions(language,preprocessorSymbols:symbols),path);
        trees.Add(tree);
        if(generatedSource)generated.Add(tree);
    }

    public List<string> Check(string label,string? reports)
    {
        var compilation=CSharpCompilation.Create(name,trees,
            references.Distinct(StringComparer.OrdinalIgnoreCase).Select(path=>MetadataReference.CreateFromFile(path)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,allowUnsafe:true));
        var diagnostics=compilation.GetDiagnostics().Where(d=>d.Severity==DiagnosticSeverity.Error).Take(5).ToArray();
        if(diagnostics.Length>0)throw new InvalidOperationException("Cannot resolve production semantics: "+
            string.Join("\n",diagnostics.Select(d=>d.ToString())));
        var forbidden=new Dictionary<(string Owner,string Reason),string>();
        foreach(var tree in trees.Except(generated)){
            var model=compilation.GetSemanticModel(tree);
            foreach(var declaration in tree.GetRoot().DescendantNodes().OfType<MemberDeclarationSyntax>()){
                if(declaration is not (BaseTypeDeclarationSyntax or DelegateDeclarationSyntax)||
                    declaration.Parent is BaseTypeDeclarationSyntax)continue;
                if(model.GetDeclaredSymbol(declaration) is not INamedTypeSymbol symbol)
                    throw new InvalidOperationException("Missing declaration symbol "+Location(declaration));
                var from=Key(symbol);
                string source=Checks.Module(from,tree.FilePath);
                if(source=="unclassified")
                    forbidden.TryAdd((from,source),$"Unclassified module for {from} ({Location(declaration)}). Assign a role and directions in Checks.cs.");
                if(!modules.TryAdd(from,source)&&modules[from]!=source)
                    forbidden.TryAdd((from,"partial"),$"Cross-module partial {from}: {modules[from]} and {source} ({Location(declaration)})");
                var span=declaration.GetLocation().GetLineSpan();
                sizes[from]=sizes.GetValueOrDefault(from)+span.EndLinePosition.Line-span.StartLinePosition.Line+1;
                var visited=new HashSet<ITypeSymbol>(SymbolEqualityComparer.Default);
                foreach(var node in declaration.DescendantNodes()){
                    if(node is not (SimpleNameSyntax or ImplicitObjectCreationExpressionSyntax or
                        ElementAccessExpressionSyntax or ConstructorInitializerSyntax or AttributeSyntax or
                        BinaryExpressionSyntax or PrefixUnaryExpressionSyntax or PostfixUnaryExpressionSyntax or
                        AssignmentExpressionSyntax or CastExpressionSyntax))continue;
                    var target=model.GetSymbolInfo(node).Symbol;
                    if(target is IAliasSymbol alias)target=alias.Target;
                    if(target==null)continue;
                    visited.Clear();
                    var member=target is IMethodSymbol { ReducedFrom:{} extension }?extension:target;
                    if(Ownership.Violation(source,from,member,node,model) is {} violation)
                        forbidden.TryAdd((from,violation),$"Forbidden {violation} ({Location(node)} {from})");
                    Visit(member as ITypeSymbol??member.ContainingType,member,node);
                    if(target is IMethodSymbol { IsGenericMethod:true } method)
                        foreach(var arg in method.TypeArguments)Visit(arg,arg,node);
                }

                // Expand the constructed type at its use site. A using directive
                // alone is not a dependency. Do not follow members or constraints
                // of the referenced type: those belong to its own declaration.
                void Visit(ITypeSymbol? type,ISymbol target,SyntaxNode node)
                {
                    if(type==null||!visited.Add(type))return;
                    if(type is IArrayTypeSymbol array)Visit(array.ElementType,array.ElementType,node);
                    if(type is IPointerTypeSymbol pointer)Visit(pointer.PointedAtType,pointer.PointedAtType,node);
                    if(type is IFunctionPointerTypeSymbol function){
                        var signature=function.Signature;
                        Visit(signature.ReturnType,signature.ReturnType,node);
                        foreach(var p in signature.Parameters)Visit(p.Type,p.Type,node);
                    }
                    if(type is not INamedTypeSymbol other)return;
                    foreach(var arg in other.TypeArguments)Visit(arg,arg,node);
                    if(other.ContainingType is {} outer)Visit(outer,outer,node);
                    if(!SymbolEqualityComparer.Default.Equals(other.ContainingAssembly,compilation.Assembly)){
                        var reason=Checks.ForbiddenPlatform(source,from,other,target,node,model);
                        if(reason!=null)forbidden.TryAdd((from,reason),
                            $"Forbidden {source} -> {reason} ({Location(node)} {from} -> {other.ToDisplayString()})");
                        return;
                    }
                    var to=Key(other);
                    if(from==to)return;
                    if(!Checks.AllowsEngine(source,from,to,target,node))
                        forbidden.TryAdd((from,to),$"Forbidden decoder access ({Location(node)} {from} -> {to})");
                    types.Add(from,to,Location(node));
                }
            }
            if(reports!=null)CollectSignals(tree);
        }
        var errors=types.Cycles(label+" type").Concat(forbidden.Values).ToList();
        foreach(var (from,to,where) in types.Links){
            // A type defined entirely by generated XAML has no module of its own.
            if(!modules.TryGetValue(to,out var target))continue;
            string source=modules[from];
            if(source==target)continue;
            var detail=$"{where} {from} -> {to}";
            moduleGraph.Add(source,target,detail);
            if(!Checks.Policy.Allows(source,target))errors.Add($"Forbidden {source} -> {target} ({detail})");
        }
        Console.WriteLine($"{label}: {trees.Count-generated.Count} sources, {generated.Count} generated for binding, "+
            $"{modules.Count} outer types, {types.Links.Count()} semantic edges, {errors.Count} type or direction violations.");
        foreach(var (from,to,where) in moduleGraph.Links.OrderBy(e=>e.From).ThenBy(e=>e.To))
            Console.WriteLine($"  {from} -> {to} ({where})");
        errors.AddRange(moduleGraph.Cycles(label+" module"));
        if(reports!=null)WriteSignals(reports);
        return errors;
    }

    static string Key(INamedTypeSymbol type)
    {
        while(type.ContainingType!=null)type=type.ContainingType;
        return type.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat);
    }
    static string Location(SyntaxNode node)=>$"{node.SyntaxTree.FilePath}:{node.GetLocation().GetLineSpan().StartLinePosition.Line+1}";

    // Advisory only. Count syntactic decisions, not execution paths. Limit
    // examples in CI but leave the complete, source-free measurements locally.
    void CollectSignals(SyntaxTree tree)
    {
        signals.Add(("file lines",tree.GetText().Lines.Count,tree.FilePath));
        static string At(SyntaxNode node)=>Location(node)+":"+(node.GetLocation().GetLineSpan().StartLinePosition.Character+1);
        foreach(var node in tree.GetRoot().DescendantNodes()){
            if(node is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AccessorDeclarationSyntax){
                int complexity=1+node.DescendantNodes(n=>n==node||n is not LocalFunctionStatementSyntax)
                    .Count(n=>n.Kind() is SyntaxKind.IfStatement or SyntaxKind.ForStatement or SyntaxKind.ForEachStatement
                        or SyntaxKind.WhileStatement or SyntaxKind.DoStatement or SyntaxKind.CatchClause or SyntaxKind.CaseSwitchLabel
                        or SyntaxKind.SwitchExpressionArm or SyntaxKind.ConditionalExpression or SyntaxKind.LogicalAndExpression
                        or SyntaxKind.LogicalOrExpression or SyntaxKind.CoalesceExpression);
                signals.Add(("method complexity",complexity,At(node)));
            }
            if(node is not BlockSyntax block)continue;
            // Exact token runs ignore comments/spacing. Avoid copying actual
            // code (which may contain literals) into reports.
            const int count=5;
            for(int i=0;i+count<=block.Statements.Count;i++){
                var run=block.Statements.Skip(i).Take(count).SelectMany(s=>s.DescendantTokens()).Select(t=>t.Text).ToArray();
                if(run.Sum(t=>t.Length)<100)continue;
                var fingerprint=string.Join('\0',run);
                var at=At(block.Statements[i]);
                if(!statements.TryAdd(fingerprint,at)){
                    signals.Add(("duplicate statements",count,statements[fingerprint]+" and "+at));
                    i+=count-1; // Avoid counting overlapping copies of the same run.
                }
            }
        }
    }

    void WriteSignals(string reports)
    {
        // Keep a single repository-relative call site for each semantic edge.
        // Names and line numbers let reviewers compare two builds without
        // copying source literals, absolute checkout paths or generated code.
        File.WriteAllLines(Path.Combine(reports,name+".dependencies.tsv"),
            types.Links.Where(edge=>modules.ContainsKey(edge.To))
                .OrderBy(edge=>edge.From,StringComparer.Ordinal).ThenBy(edge=>edge.To,StringComparer.Ordinal)
                .Select(edge=>$"{modules[edge.From]}\t{edge.From}\t{modules[edge.To]}\t{edge.To}\t{edge.Evidence}"));
        foreach(var (type,lines) in sizes){
            signals.Add(("type lines",lines,type));
            signals.Add(("dependencies",types.FanOut(type),type));
        }
        // Observe growth against the pre-refactor production snapshot. Only
        // names with >= 8 outgoing edges were retained. Small or new types
        // trigger an advisory only if they now have at least 12 dependencies.
        var previous=new Dictionary<string,int>{
            ["AnimeDesk.Shell"]=52,["AnimeDesk.MetadataHub"]=20,["AnimeDesk.PlayerWindow"]=19,
            ["AnimeDesk.LibraryScanner"]=15,["AnimeDesk.MiSansSetup"]=10,["AnimeDesk.Store"]=10,
            ["AnimeDesk.WatchRecorder"]=10,["AnimeDesk.BangumiCatalog"]=9,["AnimeDesk.BgmMerge"]=8,
            ["AnimeDesk.CaptureRegistry"]=8,["AnimeDesk.LibraryImport"]=8,["AnimeDesk.SeasonLinks"]=8,
            ["AnimeDesk.Watch"]=8,["YumeCream.Mini.Program"]=8
        };
        foreach(var type in sizes.Keys){
            var now=types.FanOut(type);
            bool known=previous.TryGetValue(type,out var before);
            if(known&&now-before>=Math.Max(4,(before+3)/4)||!known&&now>=12)
                Console.WriteLine($"REVIEW ONLY: dependency growth {type} {(known?before.ToString():"new or <8")} -> {now}.");
        }
        var thresholds=new Dictionary<string,int>{{"file lines",450},{"type lines",500},{"method complexity",20},
            {"duplicate statements",5},{"dependencies",15}};
        var data=signals.OrderBy(s=>s.Kind).ThenByDescending(s=>s.Value).ThenBy(s=>s.Where).ToArray();
        File.WriteAllLines(Path.Combine(reports,name+".tsv"),data.Select(s=>$"{s.Kind}\t{s.Value}\t{s.Where}"));
        foreach(var group in data.Where(s=>s.Value>=thresholds[s.Kind]).GroupBy(s=>s.Kind))
            Console.WriteLine($"REVIEW ONLY: {group.Count()} {group.Key} >= {thresholds[group.Key]}. "+
                string.Join(", ",group.Take(3).Select(s=>$"{s.Where} ({s.Value})")));
    }
}
