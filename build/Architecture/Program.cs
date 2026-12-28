using System.Diagnostics;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace Architecture;

internal sealed class Program(string root,string dotnet,string output)
{
    readonly string reports=Path.Combine(output,"architecture");
    static int Main(string[] args)
    {
        try{
            if(args is ["--example",var name])return Finish(Examples.Run(name));
            if(args.Length!=3)throw new ArgumentException("Expected repository, dotnet and artifacts path.");
            return Finish(new Program(args[0],args[1],args[2]).Run());
        }catch(Exception e){
            Console.Error.WriteLine("Architecture analysis incomplete. "+e.GetBaseException().Message);
            return 2;
        }
    }

    static int Finish(List<string> errors)
    {
        foreach(var error in errors)Console.WriteLine("ERROR "+error);
        if(errors.Count!=0)return 1;
        Console.WriteLine("PASS project, module and production type dependency checks.");
        return 0;
    }

    static bool TestSource(string path)=>path.StartsWith("tests/",StringComparison.OrdinalIgnoreCase);
    static bool Production(string path)=>!TestSource(path)&&!path.StartsWith("build/",StringComparison.OrdinalIgnoreCase);
    static bool Inside(string folder,string file)
    {
        var relative=Path.GetRelativePath(folder,file);
        return !Path.IsPathRooted(relative)&&relative!=".."&&!relative.StartsWith(".."+Path.DirectorySeparatorChar,StringComparison.Ordinal);
    }
    string Relative(string path)=>Path.GetRelativePath(root,path).Replace('\\','/');
    static IEnumerable<string> Discover(string dir)
    {
        foreach(var project in Directory.EnumerateFiles(dir,"*.csproj"))
            if(!project.EndsWith("_wpftmp.csproj",StringComparison.OrdinalIgnoreCase))yield return project;
        foreach(var child in new DirectoryInfo(dir).EnumerateDirectories()){
            if(child.Name.StartsWith('.')||(child.Attributes&FileAttributes.ReparsePoint)!=0||
                child.Name.ToLowerInvariant() is "bin" or "obj" or "artifacts" or "dist" or "data" or "node_modules")continue;
            foreach(var path in Discover(child.FullName))yield return path;
        }
    }

    List<string> Run()
    {
        Directory.CreateDirectory(reports);
        var projects=Discover(root).Select(Relative).Order(StringComparer.Ordinal).ToArray();
        if(!projects.Contains(Checks.App)||!projects.Contains(Checks.Mini))
            throw new InvalidOperationException("Missing production project");
        var errors=new List<string>();
        var compiled=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var evaluated=new Dictionary<string,Project[]>();
        // Evaluate before restoring, so a bad build-only cycle gets the same
        // diagnostics as a compilation cycle instead of an opaque restore failure.
        foreach(var profile in new[]{"Debug","Release","Verification"}){
            var jobs=new List<Project>();
            Parallel.ForEach(projects,new ParallelOptions{MaxDegreeOfParallelism=4},file=>{
                var project=Evaluate(file,profile,false);
                lock(jobs)jobs.Add(project);
            });
            evaluated[profile]=jobs.ToArray();
        }
        // CheckModuleBoundaries validates the shared Release inputs against
        // the source allowlist. Other configurations may not add new links.
        var shared=evaluated["Release"].Single(job=>job.File==Checks.Mini).Sources
            .Select(Relative).Where(path=>path.StartsWith("src/")).ToHashSet();
        foreach(var (profile,jobs) in evaluated)CheckInputs(jobs,profile);

        void CheckInputs(Project[] jobs,string profile)
        {
            var graph=new Graph();
            int linked=0;
            foreach(var job in jobs.OrderBy(j=>j.File)){
                if(Production(job.File)&&job.File is not (Checks.App or Checks.Mini))
                    errors.Add($"Unregistered production project: {job.File}");
                foreach(var edge in job.Edges){
                    graph.Add(job.File,edge.Target,edge.Location);
                    if(!projects.Contains(edge.Target))errors.Add("Unreviewed project reference: "+edge.Location);
                    if(Checks.ProjectViolation(job.File,edge.Target,edge.BuildOnly) is {} violation)
                        errors.Add($"{violation} ({profile}, {edge.Location})");
                }
                foreach(var path in job.Sources.Where(f=>!job.Generated.Contains(f)).Select(Relative)){
                    compiled.Add(path);
                    if(!path.StartsWith(Relative(Path.GetDirectoryName(Path.Combine(root,job.File))!)+"/"))linked++;
                    if(path.StartsWith("../")||Path.IsPathRooted(path))
                        errors.Add($"External source in {job.File}: {Path.GetFileName(path)}");
                    if(job.File==Checks.App&&path.StartsWith("mini/") ||
                        job.File==Checks.Mini&&path.StartsWith("src/")&&!shared.Contains(path))
                        errors.Add($"Forbidden {profile} linked source: {job.File} -> {path}");
                    if(Production(job.File)&&(!Production(path)&&!(profile=="Verification"&&TestSource(path))))
                        errors.Add($"Test/tool source in {job.File}: {path}");
                }
            }
            int handwritten=jobs.Sum(j=>j.Sources.Length-j.Generated.Count);
            Console.WriteLine($"{profile}: {jobs.Length} projects, {handwritten} compile inputs, {linked} linked inputs.");
            foreach(var (from,to,location) in graph.Links)Console.WriteLine($"  {from} -> {to} ({location})");
            errors.AddRange(graph.Cycles(profile+" project"));
        }
        // Several test entry points are injected by isolated WPF harnesses.
        // Report them separately; never treat test partials as product code.
        var tests=Path.Combine(root,"tests");
        if(Directory.Exists(tests)){
            var harnesses=Directory.EnumerateFiles(tests,"*.cs",SearchOption.AllDirectories)
                .Select(Relative).Where(p=>!p.Contains("/obj/")&&!p.Contains("/bin/")&&!compiled.Contains(p));
            Console.WriteLine("Test harness sources outside evaluated projects: "+string.Join(", ",harnesses.Order()));
        }
        if(errors.Count!=0)return errors;
        var roles=new HashSet<string>(StringComparer.Ordinal);
        var used=new HashSet<(string From,string To)>();
        foreach(var configuration in new[]{"Release","Debug"}){
            // MSBuild targets can append or change references and sources after
            // evaluation. Rebuild the graph with final production inputs, keeping
            // the evaluated tool/test nodes. Hidden links must not bypass the
            // static allowlists (including build-only vs runtime references).
            int previousErrors=errors.Count;
            var jobs=evaluated[configuration].ToArray();
            for(int i=0;i<jobs.Length;i++){
                var initial=jobs[i];
                if(!Production(initial.File))continue;
                var actual=jobs[i]=Evaluate(initial.File,configuration,true);
                foreach(var edge in actual.Edges.Except(initial.Edges))
                    errors.Add($"Late project reference: {actual.File} -> {edge.Target} ({edge.Location})");
                foreach(var file in actual.Sources.Except(initial.Sources,StringComparer.OrdinalIgnoreCase)){
                    if(!actual.Generated.Contains(file))
                        errors.Add($"Late source in {actual.File}: {Path.GetFileName(file)}");
                }
            }
            CheckInputs(jobs,configuration+" final production");
            if(errors.Count!=previousErrors)continue; // Do not load unapproved source text into Roslyn.
            foreach(var job in jobs.Where(j=>Production(j.File))){
                var label=$"{configuration} {Path.GetFileNameWithoutExtension(job.File)}";
                if(configuration=="Release"&&job.Name=="YumeCream")Examples.Platforms(job.References);
                var analysis=new Analysis(job.Name,job.Symbols,job.References);
                foreach(var file in job.Sources){
                    // Generated source participates in binding (e.g. XAML fields),
                    // never as a handwritten dependency origin. Do not skip user
                    // files based on a .g.cs suffix or a comment.
                    analysis.Add(Relative(file),File.ReadAllText(file),job.Generated.Contains(file));
                }
                errors.AddRange(analysis.Check(label,configuration=="Release"?reports:null));
                roles.UnionWith(analysis.Roles);
                used.UnionWith(analysis.ModuleEdges);
            }
        }
        // Incomplete builds cannot establish that a permission is unused.
        if(errors.Count==0){
            errors.AddRange(Checks.Policy.Validate(roles,used));
            Console.WriteLine($"Production policy: {roles.Count} modules, {used.Count} direct dependencies, {errors.Count} policy violations.");
        }
        return errors;
    }

    sealed record Edge(string Target,bool BuildOnly,string Location);
    sealed record Project(string File,string Name,string[] Symbols,string[] Sources,string[] References,Edge[] Edges,
        HashSet<string> Generated);

    Project Evaluate(string file,string profile,bool build)
    {
        string destination=Path.Combine(reports,Guid.NewGuid().ToString("N")+".json");
        string configuration=profile=="Verification"?"Release":profile;
        var info=new ProcessStartInfo(dotnet){UseShellExecute=false,WorkingDirectory=root,
            RedirectStandardError=true,RedirectStandardOutput=true,CreateNoWindow=true};
        foreach(var arg in new[]{"msbuild",file,"-nologo","-v:q","-p:Configuration="+configuration,
            "-p:ArtifactsPath="+output,"-getItem:Compile,ProjectReference,ReferencePath",
            "-getProperty:DefineConstants,AssemblyName,TargetFrameworks,IntermediateOutputPath,MSBuildToolsPath","-getResultOutputFile:"+destination})
            info.ArgumentList.Add(arg);
        if(profile=="Verification")info.ArgumentList.Add("-p:Verification=true");
        if(build){
            info.ArgumentList.Add("-restore");
            info.ArgumentList.Add("-p:RestoreLockedMode=true");
            info.ArgumentList.Add("-target:Build");
        }
        using var process=Process.Start(info)??throw new InvalidOperationException("MSBuild unavailable");
        var stdout=process.StandardOutput.ReadToEndAsync();
        var stderr=process.StandardError.ReadToEndAsync();
        process.WaitForExit();
        if(process.ExitCode!=0)throw new InvalidOperationException($"{file} {profile}: {stdout.Result} {stderr.Result}");
        using var result=JsonDocument.Parse(File.ReadAllBytes(destination));
        File.Delete(destination);
        var properties=result.RootElement.GetProperty("Properties");
        if(!string.IsNullOrEmpty(properties.GetProperty("TargetFrameworks").GetString()))
            throw new InvalidOperationException("Review each TFM before enabling multi-targeting: "+file);
        var items=result.RootElement.GetProperty("Items");
        string[] Paths(string name)=>items.GetProperty(name).EnumerateArray()
            .Select(item=>item.GetProperty("FullPath").GetString()!).ToArray();
        var generated=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(build){
            var intermediate=Path.GetFullPath(properties.GetProperty("IntermediateOutputPath").GetString()!,
                Path.GetDirectoryName(Path.Combine(root,file))!);
            var tools=properties.GetProperty("MSBuildToolsPath").GetString()!;
            // Only SDK targets generating inside this project's current obj
            // directory are trusted, not arbitrary files under the artifacts root.
            if(Inside(Path.Combine(output,"obj"),intermediate)){
                foreach(var source in items.GetProperty("Compile").EnumerateArray()){
                    var path=source.GetProperty("FullPath").GetString()!;
                    if(Inside(intermediate,path)&&Inside(tools,source.GetProperty("DefiningProjectFullPath").GetString()!))
                        generated.Add(path);
                }
            }
        }
        return new(file,properties.GetProperty("AssemblyName").GetString()!,
            properties.GetProperty("DefineConstants").GetString()!.Split(';',StringSplitOptions.RemoveEmptyEntries),
            Paths("Compile"),Paths("ReferencePath"),items.GetProperty("ProjectReference").EnumerateArray().Select(ReadEdge).ToArray(),generated);
    }

    Edge ReadEdge(JsonElement item)
    {
        var target=Relative(item.GetProperty("FullPath").GetString()!);
        var origin=item.GetProperty("DefiningProjectFullPath").GetString()!;
        var identity=item.GetProperty("Identity").GetString()!.Replace('\\','/');
        var nodes=XDocument.Load(origin,LoadOptions.SetLineInfo).Descendants()
            .Where(n=>n.Name.LocalName=="ProjectReference"&&n.Attribute("Include")!=null).ToArray();
        var match=nodes.FirstOrDefault(n=>n.Attribute("Include")!.Value.Replace('\\','/')==identity);
        if(match==null&&nodes.Length==1)match=nodes[0];
        var line=match is IXmlLineInfo loc?":"+loc.LineNumber:" (evaluated include)";
        bool buildOnly=item.TryGetProperty("ReferenceOutputAssembly",out var r)&&
            string.Equals(r.GetString(),"false",StringComparison.OrdinalIgnoreCase);
        return new(target,buildOnly,(buildOnly?"build-only ":"compile ")+Relative(origin)+line);
    }
}
