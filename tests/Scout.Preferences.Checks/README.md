# Preferences editor checks

Run `dotnet run --project tests/Scout.Preferences.Checks -c Release` on Windows.

The test links the production `PreferencesWindow`, `BrandArt`, and `AccentTheme` sources into a WPF process without MainWindow, native hotkeys, settings writes, or indexing. It verifies snapshots of untouched sections, immediate checkbox updates, the 200 ms slider debounce and navigation flush, host-confirmed save states, visible errors, available navigation after errors, section navigation, filtering and accessible control names.

PNG evidence is written to `docs/qa-local-9/`. It uses the shipped Theme.xaml, Lucide.xaml, IconButton and ScrollBar styles plus the actual Inter font files. The composed header is extracted from MainWindow.xaml with handlers removed, the inactive halo omitted and MascotView replaced by the same BrandArt vector. MainWindow's header geometry and internal page padding are preserved. The final visual fixture uses Inter, active transparency and motion switches, and tint 35%; test assertions exercise other saved values before that visual fixture is set.

These offscreen renders verify WPF layout. They do not confirm live acrylic composition, native drag, operating-system hooks, or user acceptance of the resulting design.
