using YAT.Application.Graphs;

namespace YAT.Application.Abstractions.Settings;

public interface IGraphAppearanceDefaultsStore
{
    GraphFontSizes Load();

    bool Save(GraphFontSizes fontSizes);
}
