namespace Scout.Core;
public sealed partial class IndexStore
{
    // Lazy enumeration keeps each discovery turn independent of directory size.
    // A failure during MoveNext still invalidates completeness, preventing pruning.
    static IEnumerable<string> EnumerateCatalogEntries(string directory,CancellationToken token,Action<Exception> failed)
    {
        IEnumerator<string> entries;
        try{entries=Directory.EnumerateFileSystemEntries(directory).GetEnumerator();}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException){failed(error);yield break;}
        using(entries)
        while(true)
        {
            token.ThrowIfCancellationRequested();bool more;string? path=null;
            try{more=entries.MoveNext();if(more)path=entries.Current;}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){failed(error);yield break;}
            if(!more)yield break;
            yield return path!;
        }
    }
}
