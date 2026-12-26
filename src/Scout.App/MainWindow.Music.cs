using Scout.Core;
namespace Scout;

public partial class MainWindow
{
    void SeekRefused(){if(!exiting)NotifyFailure(UiText.Get(UiStrings.NowPlayingSeekRefused));}
}
