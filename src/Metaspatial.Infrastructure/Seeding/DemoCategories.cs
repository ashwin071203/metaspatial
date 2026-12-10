namespace Metaspatial.Infrastructure.Seeding;

/// <summary>The demo company's product categories. Real workspaces define their own (master data).</summary>
public static class DemoCategories
{
    public const string Smartphones = "Smartphones";
    public const string Laptops = "Laptops";
    public const string Televisions = "Televisions";
    public const string Audio = "Audio";
    public const string Networking = "Networking";
    public const string Accessories = "Accessories";
    public const string Appliances = "Appliances";
    public const string Wearables = "Wearables";

    public static readonly string[] All = [Smartphones, Laptops, Televisions, Audio, Networking, Accessories, Appliances, Wearables];
}
