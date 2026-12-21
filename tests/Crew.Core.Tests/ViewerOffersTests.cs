using Crew.Core.Handlers;

namespace Crew.Core.Tests;

public class ViewerOffersTests
{
    private static FileHandler Viewer(string slug, params string[] extensions) =>
        new(slug, slug + " viewer", "", "", "", HandlerKinds.Viewer, extensions, [], []);

    private static readonly FileHandler React = Viewer("react", ".tsx", ".jsx");
    private static readonly FileHandler Markdown = Viewer("markdown", ".md");

    private static string File() => Path.Combine(Directory.CreateTempSubdirectory("crew-offers").FullName, "offers.txt");

    [Fact] public void A_file_whose_viewer_is_in_the_gallery_but_not_installed_gets_it_offered()
    {
        var offers = new ViewerOffers(File());
        Assert.Equal("react", offers.For("src/AttachmentViewer.tsx", [React, Markdown], [Markdown])?.Slug);
        Assert.Null(offers.For("README.md", [React, Markdown], [Markdown])); // installed
        Assert.Null(offers.For("app.py", [React, Markdown], [])); // no viewer for it
    }

    [Fact] public void An_answered_offer_isnt_made_again_even_after_a_restart()
    {
        var file = File();
        new ViewerOffers(file).Answer("react");
        var later = new ViewerOffers(file);
        Assert.Null(later.For("a.tsx", [React], []));
        Assert.Equal("markdown", later.For("a.md", [React, Markdown], [])?.Slug);
    }
}
