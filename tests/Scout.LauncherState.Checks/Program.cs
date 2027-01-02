using Scout;

int checks=0;
void Check(bool pass,string message)
{
    if(!pass)
    {
        throw new Exception("FAIL "+message);
    }
    checks++;
    Console.WriteLine("PASS "+message);
}

HotkeyChecks.Run(Check);
ShortcutMapChecks.Run(Check);
HoldKeyChecks.Run(Check);
ResultPublisherChecks.Run(Check);
BestMatchRowChecks.Run(Check);
WidgetOrderChecks.Run(Check);
AssistantChecks.Run(Check);
RequestChecks.Run(Check);
RepairChecks.Run(Check);
PlanChecks.Run(Check);
ReminderChecks.Run(Check);
GuessChecks.Run(Check);
PlaceChecks.Run(Check);
OwnPlaceChecks.Run(Check);
MeantChecks.Run(Check);
ResultRefreshChecks.Run(Check);
LauncherSurfaceChecks.Run(Check);
SearchTimingChecks.Run(Check);
LauncherQueryPlanChecks.Run(Check);
TrackLineChecks.Run(Check);
LevelQueryChecks.Run(Check);
SpringChecks.Run(Check);
HealthChecks.Run(Check);
Console.WriteLine($"{checks} launcher state checks passed.");
