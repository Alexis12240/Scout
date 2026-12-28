using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Scout.Core;
namespace Scout;

// Photos are seen, not read: a grid when only they are asked for, and a row under the results of everything.
public partial class MainWindow
{
    internal const int PhotoColumns=3;
    readonly PhotoShelf photoShelf=new();
    DataTemplate? rowTemplate;
    ItemsPanelTemplate? rowPanel;
    bool photoGrid;

    void PreparePhotos()
    {
        PhotoShelfHost.Child=photoShelf;
        photoShelf.Opened+=async item=>await ExecuteItem(item);
        photoShelf.AllAsked+=()=>ChooseFilter(SearchModes.Photos);
    }
    void NamePhotoShelf()=>photoShelf.Name();
    void ShowPhotoGrid(bool grid)
    {
        if(photoGrid==grid)return;
        photoGrid=grid;scroller?.Stop();
        rowTemplate??=Results.ItemTemplate;rowPanel??=Results.ItemsPanel;
        if(grid)LayPhotos(Results);
        else
        {
            Results.ItemTemplate=rowTemplate;Results.ItemsPanel=rowPanel;ScrollViewer.SetCanContentScroll(Results,true);
            PhotoPictures.Forget();
        }
    }
    /// <summary>The same list, with its rows as pictures in columns: choosing, opening and the actions stay the same.</summary>
    internal static void LayPhotos(ListBox list)
    {
        var columns=new FrameworkElementFactory(typeof(UniformGrid));columns.SetValue(UniformGrid.ColumnsProperty,PhotoColumns);
        ScrollViewer.SetCanContentScroll(list,false);
        list.ItemsPanel=new ItemsPanelTemplate(columns);
        list.ItemTemplate=new DataTemplate{VisualTree=new FrameworkElementFactory(typeof(PhotoTile))};
    }
    /// <summary>Up and down change of row. The sides belong to the text until the person is already among the photos.</summary>
    bool StepPhoto(Key key)
    {
        if(!photoGrid||compact||Results.Items.Count==0||Keyboard.Modifiers!=ModifierKeys.None||!QueryBox.IsKeyboardFocusWithin&&!Results.IsKeyboardFocusWithin)return false;
        if(key is Key.Left or Key.Right&&!results.UserSelected&&!Results.IsKeyboardFocusWithin)return false;
        if(PhotoStep(Results.SelectedIndex,Results.Items.Count,key) is not {} next)return false;
        Results.SelectedIndex=next;Results.ScrollIntoView(Results.SelectedItem);
        return true;
    }
    internal static int? PhotoStep(int at,int count,Key key)
    {
        int step=key switch{Key.Down=>PhotoColumns,Key.Up=>-PhotoColumns,Key.Right=>1,Key.Left=>-1,_=>0};
        if(step==0)return null;
        if(at<0)return 0;
        int next=at+step;
        // From a full row to a shorter one it goes to the last photo; at the edges it stays.
        if(next>=count)return key==Key.Down&&at/PhotoColumns<(count-1)/PhotoColumns?count-1:at;
        return next<0?at:next;
    }
    /// <summary>What stays in the list once the photos go to their row.</summary>
    List<ResultItem> ShelvePhotos(List<ResultItem> ranked,string selectedMode,string query)
    {
        var photos=selectedMode==SearchModes.All&&query.Length>0?PhotoShelf.Take(ranked):[];
        photoShelf.Show(photos);
        PhotoShelfHost.Visibility=photos.Count>0?Visibility.Visible:Visibility.Collapsed;
        return ranked;
    }
}
