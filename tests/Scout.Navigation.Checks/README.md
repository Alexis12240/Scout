# Internal navigation checks

Run `dotnet run --project tests/Scout.Navigation.Checks -c Release` on Windows.

The suite executes production InternalPages.cs inside a minimal WPF shell. It checks the regression where About was placed in PreviewHost while preferences remained in InternalPageHost: About must replace the previous editor, close it once, hide competing content, remove its old subtree, and restore launcher input on Back. It also checks preview resumption only after leaving internal pages, with guards for selection cards and an active web browser.

The shell excludes database access, settings writes, native hooks, discovery and worker processes. This is a navigation regression test, not live acrylic or screenshot acceptance.
