namespace SkillsSwap.Models;

public static class CategoryGlyph
{
    // These are the original homepage glyphs, tinted by the existing icon CSS.
    public static string For(string? slug) => slug switch
    {
        "education" or "languages-education" => "🎓",
        "technology" => "💻",
        "handmade" or "design-creative" => "🎨",
        "entertainment" or "media-lifestyle" => "🎬",
        "business" => "💼",
        "health" or "health-fitness" or "health-wellness" => "❤️",
        _ => "📁"
    };
}
