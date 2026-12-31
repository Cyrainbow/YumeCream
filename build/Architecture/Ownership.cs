using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Operations;

namespace Architecture;

// Module direction permits a view to read a model. It does not give the
// view permission to mutate playback, collections or committed user edits.
internal static class Ownership
{
    internal static string? Violation(string role,string owner,ISymbol member,SyntaxNode node,SemanticModel model)
    {
        // The host can construct GalleryFiles and the page can request a file
        // transaction. Neither may bypass it to copy or recycle individual paths.
        var receiver=member as INamedTypeSymbol??member.ContainingType;
        if(role!="gallery-files"&&receiver?.Name is "GalleryCopies" or "GalleryRecycle" or "GalleryRecovery"
            &&receiver.ContainingNamespace.ToDisplayString()=="AnimeDesk")
            return "gallery file implementation "+receiver.Name;
        // Match the actual write site even when the owner property was read
        // earlier. Reading an indexed item or rebinding a local is harmless.
        bool borrowed=false;
        if(member is ILocalSymbol local){
            if(local.Type.ContainingNamespace?.ToDisplayString() is not ("System.Collections.Generic" or "System.Collections")||
                model.GetOperation(node) is not ILocalReferenceOperation use||!Mutates(use)||
                Origin(use,model) is not {} property)return null;
            member=property;
            borrowed=true;
        }
        if(member is not (IPropertySymbol or IMethodSymbol)||node is not SimpleNameSyntax name||
            member.ContainingType is not {ContainingType:null} type||type.ContainingNamespace.ToDisplayString()!="AnimeDesk")return null;

        var key=type.Name+"."+member.Name;
        // Only wire the gallery to its backing rows here. Queries go through
        // the archive even if a future view is another part of Shell.
        bool InjectedInto(string consumer)=>node.Parent is MemberAccessExpressionSyntax access&&
            access.Name==name&&access.Parent is ArgumentSyntax {Parent.Parent:BaseObjectCreationExpressionSyntax creation}&&
            model.GetTypeInfo(creation).Type?.ToDisplayString()==consumer;
        if(owner=="AnimeDesk.Shell"&&key is "LibraryState.History" or "WatchSession.Seconds"
            or "LibraryScanner.Matcher" or "LibraryScanner.Matches")
            return "raw library query "+key;
        if(key is "LibraryState.Captures" or "LibraryState.Gallery"&&
            (role is "gallery-ui" or "gallery-files"||owner=="AnimeDesk.Shell"&&!InjectedInto("AnimeDesk.GalleryArchive")))
            return "raw library query "+key;
        if(member is IMethodSymbol method){
            bool allowed=key switch{
                "Watch.Update"=>owner=="AnimeDesk.WatchRecorder",
                "Watch.MarkUnwatched" or "Watch.Rewatch"=>owner=="AnimeDesk.SeasonEdits",
                "CaptureIdentity.FoldDuplicates"=>role=="storage",
                "GalleryArchive.Register"=>owner=="AnimeDesk.CaptureRegistry",
                "GalleryArchive.AddImports" or "GalleryArchive.Relocate" or "GalleryArchive.Remove" or "GalleryArchive.EnsureCaptureIds"
                    =>role=="gallery-files"&&owner=="AnimeDesk.GalleryFiles",
                "GalleryArchive.SetDisplay" or "GalleryArchive.CreateAlbum" or "GalleryArchive.RenameAlbum"
                    or "GalleryArchive.DeleteAlbum" or "GalleryArchive.SetFavorite" or "GalleryArchive.SetAlbum"
                    or "GalleryArchive.Link"=>role=="gallery-ui"||owner=="AnimeDesk.GalleryArchive",
                "GalleryArchive.ToggleFavorite" when method.Parameters is [{Type.Name:"Capture"}]=>owner=="AnimeDesk.CaptureRegistry",
                "LibraryScanner.Apply"=>owner is "AnimeDesk.LibraryImport" or "AnimeDesk.LibraryScanner",
                "LibraryScanner.Detach" or "LibraryScanner.Unbind" or "LibraryScanner.MoveRoot"
                    or "LibraryScanner.Reassign" or "LibraryScanner.RefreshAndSaveAsync"=>role=="library",
                "BgmMerge.Apply" or "BgmMerge.ApplyEpisodeTitles"=>owner is "AnimeDesk.MetadataWriter" or "AnimeDesk.BgmMerge",
                "MetadataWriter.Merge"=>owner is "AnimeDesk.MetadataBatchRunner" or "AnimeDesk.ManualMatch",
                "MetadataWriter.RestoreFields"=>owner=="AnimeDesk.FieldSelection",
                "MetadataWriter.MarkPending"=>owner=="AnimeDesk.MetadataBatchRunner",
                "MetadataWriter.RecordNotices" or "MetadataWriter.ImportTitles"=>owner=="AnimeDesk.MetadataJobs",
                "MetadataJobs.Cancel" or "MetadataJobs.Dispose" or "MetadataJobs.RunAsync"
                    when role is "metadata-match" or "metadata-discovery"||
                        owner is "AnimeDesk.MatchDialog" or "AnimeDesk.DiscoveryPage" or "AnimeDesk.SeasonInfoPage"=>false,
                "Store.Save" or "Store.SaveEdits"=>role=="storage"||owner=="AnimeDesk.ProfileWrites",
                // The composition root passes the checkpoint as a delegate.
                // Calling it from the window would bypass the queue checks.
                "Store.SavePlayback"=>role=="storage"||owner=="AnimeDesk.Shell"&&InjectedInto("AnimeDesk.WatchRecorder"),
                "Store.Backup" or "Store.AutoBackup" or "Store.BackupBeforeChangeAsync" or "Store.Restore"
                    or "Store.Preview" or "Store.CheckRecords"=>role=="storage"||owner=="AnimeDesk.BackupCoordinator",
                _ when type.Name=="MediaChanges"=>role=="library",
                _ when role is "query" or "gallery" or "gallery-files"=>type.Name is not ("SeasonEdits" or "ArchiveEdits"
                    or "ImportSession" or "MediaEdits" or "LibraryImport" or "EpisodeAssignment"),
                _=>true
            };
            return allowed?null:"write entry "+key;
        }

        // A fresh object can be assembled before it has an owner. This does
        // not exempt an assignment to a live property, even on a local.
        if(role!="query"&&!borrowed&&key is "LibraryState.Seasons" or "Season.Episodes" or "Episode.Files"&&
            name.Parent is AssignmentExpressionSyntax {Parent:InitializerExpressionSyntax {Parent:BaseObjectCreationExpressionSyntax}} init&&
            init.Left==name)return null;

        // An episode move transfers references, watched flags and the pending
        // auto-start counter. It never writes a position or a favorite flag.
        bool canWrite=key switch{
            "MediaFile.Position" or "MediaFile.Played" or "MediaFile.UpdatedUtc" or "Season.Round"
                =>owner is "AnimeDesk.Watch" or "AnimeDesk.SeasonEdits",
            "MediaFile.EndedNaturally"=>owner is "AnimeDesk.Watch" or "AnimeDesk.SeasonEdits" or "AnimeDesk.WatchRecorder",
            "MediaFile.Duration" or "WatchSession.Seconds" or "WatchSession.Position"=>owner=="AnimeDesk.Watch",
            "Season.AutoStartSeconds" or "Episode.Watched"=>owner is "AnimeDesk.Watch" or "AnimeDesk.SeasonEdits" or "AnimeDesk.EpisodeAssignment",
            "Season.Rating" or "Season.Favorite"=>owner=="AnimeDesk.SeasonEdits",
            "Season.Status" or "Season.Manual"=>owner is "AnimeDesk.Watch" or "AnimeDesk.SeasonEdits"||
                owner=="AnimeDesk.BgmMerge"&&name.FirstAncestorOrSelf<MethodDeclarationSyntax>()?.Identifier.ValueText=="Wish",
            "Season.Review" or "Season.Draft" or "Season.DraftActive" or "Season.ReviewUtc"=>owner=="AnimeDesk.ReviewViewModel",
            "LibraryState.History"=>owner is "AnimeDesk.Watch" or "AnimeDesk.Store" or "AnimeDesk.ArchiveEdits",
            "LibraryState.Captures"=>owner is "AnimeDesk.GalleryArchive" or "AnimeDesk.Store" or "AnimeDesk.ArchiveEdits",
            "LibraryState.Gallery"=>false,
            "GallerySettings.StorageRoot" or "GallerySettings.RestoredRoot"
                or "GallerySettings.RetainedCopies" or "GallerySettings.DeleteReceipt"=>owner is "AnimeDesk.GalleryArchive" or "AnimeDesk.Store",
            _ when type.Name=="GallerySettings"=>owner=="AnimeDesk.GalleryArchive",
            "LibraryState.Seasons"=>owner is "AnimeDesk.ArchiveEdits" or "AnimeDesk.LibraryScanner" or "AnimeDesk.Store"
                or "AnimeDesk.SeasonRetention" or "AnimeDesk.MetadataWriter",
            "Season.Episodes"=>owner is "AnimeDesk.LibraryScanner" or "AnimeDesk.EpisodeAssignment",
            "Episode.Files"=>owner is "AnimeDesk.LibraryScanner" or "AnimeDesk.EpisodeAssignment" or "AnimeDesk.MediaPathClaims"
                or "AnimeDesk.OverwrittenCuts",
            "Settings.Filters" or "Settings.Sort" or "Settings.Group"=>owner=="AnimeDesk.ShelfPreferences",
            "Capture.Id"=>owner=="AnimeDesk.CaptureIdentity",
            "Capture.Favorite"=>owner is "AnimeDesk.GalleryArchive" or "AnimeDesk.CaptureIdentity",
            "Capture.FileId"=>owner is "AnimeDesk.CaptureRegistry" or "AnimeDesk.GalleryArchive",
            "Capture.Path" or "Capture.StorageRoot"=>owner is "AnimeDesk.CaptureRegistry" or "AnimeDesk.GalleryArchive"
                or "AnimeDesk.GalleryFiles" or "AnimeDesk.Store",
            "Capture.AlbumIds"=>owner is "AnimeDesk.CaptureIdentity" or "AnimeDesk.GalleryArchive",
            "Capture.Imported"=>owner=="AnimeDesk.GalleryFiles",
            "Capture.GroupId" or "Capture.CreatedUtc" or "Capture.Position" or "Capture.Subtitles"
                =>owner=="AnimeDesk.CaptureRegistry",
            "Capture.EpisodeId" or "Capture.SeasonId"=>owner is "AnimeDesk.CaptureRegistry" or "AnimeDesk.EpisodeAssignment" or "AnimeDesk.GalleryArchive",
            "WatchSession.Id" or "WatchSession.StartedUtc" or "WatchSession.FileId" or "WatchSession.Round"
                =>owner is "AnimeDesk.WatchRecorder" or "AnimeDesk.Watch",
            "WatchSession.EpisodeId" or "WatchSession.SeasonId"=>owner is "AnimeDesk.WatchRecorder" or "AnimeDesk.Watch" or "AnimeDesk.EpisodeAssignment",
            _=>role is not ("query" or "metadata-ui" or "metadata-match" or "metadata-discovery" or "gallery" or "gallery-ui" or "gallery-files")||
                type.Name is not ("Season" or "MediaFile" or "Episode" or "WatchSession"
                    or "Capture" or "LibraryState" or "Settings" or "BangumiSnapshot")
        };
        return !canWrite&&(borrowed||Mutates(name,model))?"model write "+key:null;
    }

    // Trace direct local bindings and simple reassignments back to the
    // property. Identity-preserving casts are transparent, calls (including
    // ToList), object creation and indexer reads never propagate ownership.
    // This is intentionally intraprocedural, not a general alias analysis.
    static IPropertySymbol? Origin(ILocalReferenceOperation use,SemanticModel model)
    {
        IOperation? value=use;
        while(true){
            switch(value){
                case IPropertyReferenceOperation property:return property.Property;
                case IConversionOperation {OperatorMethod:null} cast:value=cast.Operand;continue;
                case IParenthesizedOperation parens:value=parens.Operand;continue;
                case ILocalReferenceOperation reference:
                    var local=reference.Local;
                    if(local.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax() is not {} decl||
                        decl.FirstAncestorOrSelf<BlockSyntax>() is not {} scope)return null;
                    var source=decl switch{
                        VariableDeclaratorSyntax=>(model.GetOperation(decl) as IVariableDeclaratorOperation)?.Initializer?.Value,
                        SingleVariableDesignationSyntax {Parent:PatternSyntax pattern}
                            when model.GetOperation(pattern)?.Parent is IIsPatternOperation test=>test.Value,
                        _=>null
                    };
                    foreach(var assign in scope.DescendantNodes().OfType<AssignmentExpressionSyntax>()){
                        if(assign.SpanStart>=reference.Syntax.SpanStart)break;
                        if(assign.Span.End>reference.Syntax.SpanStart||
                            assign.Left is not IdentifierNameSyntax left||left.Identifier.ValueText!=local.Name||
                            !SymbolEqualityComparer.Default.Equals(model.GetSymbolInfo(left).Symbol,local)||
                            model.GetOperation(assign) is not ISimpleAssignmentOperation binding)continue;
                        // An assignment in an unrelated branch or callback
                        // cannot establish that a previously live alias is safe.
                        if(assign.Parent is ExpressionStatementSyntax {Parent:BlockSyntax block}&&block.Span.Contains(reference.Syntax.Span))
                            source=binding.Value;
                    }
                    if(source==null||source.Syntax.Span.End>reference.Syntax.SpanStart)return null;
                    value=source;
                    continue;
                default:return null;
            }
        }
    }

    // Inspect the actual reference. Reading an indexed item, or mutating a
    // separate list produced by ToList(), is not a write to the source list.
    // Mutations through heap aliases or arbitrary callbacks still require review.
    static bool Mutates(SimpleNameSyntax name,SemanticModel model)
    {
        var node=name.Parent switch{
            MemberAccessExpressionSyntax access when access.Name==name=>access,
            MemberBindingExpressionSyntax binding=>binding,
            _=>(SyntaxNode)name
        };
        return model.GetOperation(node) is IPropertyReferenceOperation property&&Mutates(property);
    }

    static bool Mutates(IOperation use)
    {
        while(true){
            switch(use.Parent){
                case IAssignmentOperation assignment:return assignment.Target==use&&use is not ILocalReferenceOperation;
                case IArgumentOperation {Parameter.Ordinal:0,Parent:IInvocationOperation change}:
                    return change.TargetMethod.ContainingType.ToDisplayString()=="AnimeDesk.MediaChanges"&&
                        change.TargetMethod.Name is "Add" or "Remove" or "RemoveWhere";
                case IIncrementOrDecrementOperation:return true;
                case ITupleOperation or IParenthesizedOperation or IConversionOperation:
                    use=use.Parent;break;
                case IPropertyReferenceOperation {Property.IsIndexer:true} index when index.Instance==use:
                    use=index;break;
                case IInvocationOperation invocation when invocation.Instance==use:
                    return Mutator(invocation.TargetMethod);
                case IMethodReferenceOperation reference when reference.Instance==use:
                    return Mutator(reference.Method);
                case IConditionalAccessOperation conditional when conditional.Operation==use:
                    return conditional.WhenNotNull switch{
                        IInvocationOperation {Instance:IConditionalAccessInstanceOperation} call=>Mutator(call.TargetMethod),
                        IAssignmentOperation {Target:IPropertyReferenceOperation {Instance:IConditionalAccessInstanceOperation}}=>true,
                        IIncrementOrDecrementOperation {Target:IPropertyReferenceOperation {Instance:IConditionalAccessInstanceOperation}}=>true,
                        _=>false
                    };
                default:return false;
            }
        }

        static bool Mutator(IMethodSymbol method)=>!method.IsStatic&&
            method.ContainingNamespace.ToDisplayString() is "System.Collections.Generic" or "System.Collections"&&
            method.Name is "Add" or "AddRange" or "TryAdd" or "Clear" or "Insert" or "InsertRange" or "Remove"
                or "RemoveAll" or "RemoveAt" or "RemoveRange" or "Sort" or "Reverse" or "UnionWith" or "ExceptWith"
                or "RemoveWhere" or "IntersectWith" or "SymmetricExceptWith";
    }
}
