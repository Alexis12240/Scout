# HTML resource-root verification

`dotnet run --project tests/Scout.Html.Checks -c Release` runs the real WPF/WebView2 renderer in an offscreen window. It does not open Scout or use its data/profile.

Nested documentation pages now keep their document-relative URL under a bounded site root. Discovery checks at most three parent folders. A parent must contain an existing `index.html` or `index.htm` and contain an existing parent-relative resource referenced by the selected page (`link`, `script`, `img`, `source`, `video`, or `audio`). A drive root is never selected. Only the first 256 KiB of the HTML is inspected; the source is never rewritten. Otherwise the immediate document folder remains the mapping root. Plain HTML navigation links alone do not widen the mapping.

This permits Sphinx pages such as `whatsnew/3.12.html` to load `../_static/pydoctheme.css`, scripts, images, and sibling HTML pages within the same documentation tree. It deliberately does not infer arbitrary project roots, serve resources above the selected site, or expand beyond three parent levels. Documents without a recognizable site entry point retain the immediate-folder behavior.

Checks cover rendered parent CSS, JS, SVG images, canvas pixels, encoded filenames, sibling-page/back navigation, source lookup containment, maximum parent depth, host separation, pause/resume, and disposal during initialization. When installed, the actual read-only file `C:\Work\tools\Python312\Doc\html\whatsnew\3.12.html` is also rendered: CSSOM confirms `pydoctheme.css`, the sidebar exists, and an image successfully decodes. Captures are written only under the test output's `html-fixture` directory. Its isolated WebView2 profile is also there.

The real Python capture displays the document's dark theme, heading styling, callout, links, and Python logo. At narrow widths its own responsive CSS collapses the sidebar, as it does in a narrow browser viewport; this is not a missing stylesheet.
