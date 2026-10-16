using System.Collections.ObjectModel;
namespace Scout.Core;

public static class ResultReconciler
{
    // Preserve unchanged objects and emit granular changes, never a collection Reset.
    public static bool Apply<T>(ObservableCollection<T> current,IReadOnlyList<T> next,Func<T,string> key,Func<T,T,bool> equivalent)
    {
        bool changed=false;
        for(int i=0;i<next.Count;i++)
        {
            var target=next[i];int existing=-1;
            for(int j=i;j<current.Count;j++)if(StringComparer.OrdinalIgnoreCase.Equals(key(current[j]),key(target))){existing=j;break;}
            if(existing<0){current.Insert(i,target);changed=true;}
            else
            {
                if(existing!=i){current.Move(existing,i);changed=true;}
                if(!equivalent(current[i],target)){current[i]=target;changed=true;}
            }
        }
        while(current.Count>next.Count){current.RemoveAt(current.Count-1);changed=true;}
        return changed;
    }
}
