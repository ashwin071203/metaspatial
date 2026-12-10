using Metaspatial.Domain.Inventory;
using Metaspatial.Domain.Logistics;

namespace Metaspatial.Infrastructure.Seeding;

/// <summary>Static reference data for the simulated South India electronics network. Brands are fictional.</summary>
public static class DemoCatalog
{
    public sealed record ProductSeed(string Sku, string Name, string Category, decimal Cost, decimal Price, decimal VolumeM3,
        decimal WeightKg, decimal NetworkDailyDemand);

    public static readonly ProductSeed[] Products =
    [
        new("SPH-VNO-128", "Voltis Nova 5G 128GB", DemoCategories.Smartphones, 14500, 18999, 0.0018m, 0.45m, 180),
        new("SPH-VNO-256", "Voltis Nova 5G 256GB", DemoCategories.Smartphones, 16800, 21999, 0.0018m, 0.45m, 120),
        new("SPH-VEP-256", "Voltis Edge Pro 256GB", DemoCategories.Smartphones, 42000, 54999, 0.0020m, 0.50m, 45),
        new("SPH-KA15-064", "Kairo A15 64GB", DemoCategories.Smartphones, 8200, 10999, 0.0016m, 0.40m, 260),
        new("SPH-KA15-128", "Kairo A15 128GB", DemoCategories.Smartphones, 9400, 12499, 0.0016m, 0.40m, 210),
        new("SPH-KM30-512", "Kairo M30 Ultra 512GB", DemoCategories.Smartphones, 61000, 79999, 0.0022m, 0.55m, 18),
        new("LAP-OA14-I5", "Orbix Air 14 Core i5 16GB", DemoCategories.Laptops, 48000, 62990, 0.0120m, 2.4m, 40),
        new("LAP-OA14-I7", "Orbix Air 14 Core i7 16GB", DemoCategories.Laptops, 61000, 78990, 0.0120m, 2.4m, 22),
        new("LAP-OP16-CR", "Orbix Pro 16 Creator", DemoCategories.Laptops, 98000, 129990, 0.0160m, 3.2m, 9),
        new("LAP-LB15-R5", "Lumen Book 15 Ryzen 5", DemoCategories.Laptops, 38000, 49990, 0.0130m, 2.6m, 55),
        new("LAP-LCB-11", "Lumen Chromebook 11", DemoCategories.Laptops, 14500, 19990, 0.0080m, 1.6m, 70),
        new("TV-LV-32HD", "Lumen Vision 32\" HD", DemoCategories.Televisions, 9800, 13490, 0.060m, 5m, 70),
        new("TV-LV-43FHD", "Lumen Vision 43\" Full HD", DemoCategories.Televisions, 18500, 24990, 0.110m, 9m, 85),
        new("TV-LV-55UHD", "Lumen Vision 55\" 4K", DemoCategories.Televisions, 32000, 42990, 0.210m, 16m, 60),
        new("TV-LV-65QLED", "Lumen Vision 65\" 4K QLED", DemoCategories.Televisions, 58000, 76990, 0.310m, 24m, 24),
        new("TV-VC-75", "Voltis Cinema 75\" 4K", DemoCategories.Televisions, 98000, 129990, 0.420m, 34m, 8),
        new("AUD-KP-ANC", "Kairo Pods ANC", DemoCategories.Audio, 2600, 3999, 0.0009m, 0.2m, 220),
        new("AUD-KP-LITE", "Kairo Pods Lite", DemoCategories.Audio, 1100, 1799, 0.0008m, 0.15m, 380),
        new("AUD-VSB-21", "Voltis Soundbar 2.1", DemoCategories.Audio, 8900, 12990, 0.045m, 6m, 35),
        new("AUD-VPS-01", "Voltis Party Speaker", DemoCategories.Audio, 5600, 7990, 0.030m, 4.5m, 40),
        new("AUD-OSH-01", "Orbix Studio Headphones", DemoCategories.Audio, 4200, 6499, 0.0040m, 0.6m, 75),
        new("NET-OM6-3P", "Orbix Mesh Wi-Fi 6 (3-pack)", DemoCategories.Networking, 9800, 13990, 0.0090m, 1.8m, 30),
        new("NET-ORX-3000", "Orbix Router AX3000", DemoCategories.Networking, 3200, 4799, 0.0050m, 0.9m, 95),
        new("NET-O5G-HS", "Orbix 5G Hotspot", DemoCategories.Networking, 4800, 6999, 0.0020m, 0.4m, 45),
        new("NET-OSW-24", "Orbix 24-port Switch", DemoCategories.Networking, 11500, 15990, 0.0180m, 3.5m, 12),
        new("ACC-GAN-65", "65W GaN Charger", DemoCategories.Accessories, 850, 1499, 0.0006m, 0.15m, 420),
        new("ACC-PB-20K", "20000mAh Power Bank", DemoCategories.Accessories, 1100, 1999, 0.0009m, 0.4m, 350),
        new("ACC-USBC-2M", "USB-C Cable 2m", DemoCategories.Accessories, 180, 399, 0.0002m, 0.05m, 900),
        new("ACC-WM-01", "Wireless Mouse", DemoCategories.Accessories, 450, 899, 0.0005m, 0.1m, 300),
        new("ACC-MKB-01", "Mechanical Keyboard", DemoCategories.Accessories, 2100, 3499, 0.0030m, 0.9m, 85),
        new("ACC-LBP-15", "Laptop Backpack 15\"", DemoCategories.Accessories, 1200, 2199, 0.0120m, 0.8m, 110),
        new("APL-AP-400", "Air Purifier 400", DemoCategories.Appliances, 8800, 12990, 0.080m, 7m, 28),
        new("APL-RV-S7", "Robot Vacuum S7", DemoCategories.Appliances, 14500, 21990, 0.050m, 5m, 22),
        new("APL-MW-28", "Convection Microwave 28L", DemoCategories.Appliances, 9200, 12990, 0.090m, 14m, 30),
        new("APL-IC-SM", "Smart Induction Cooktop", DemoCategories.Appliances, 2400, 3499, 0.020m, 2.8m, 60),
        new("APL-WP-RO", "RO Water Purifier", DemoCategories.Appliances, 9800, 14990, 0.070m, 8m, 26),
        new("WRB-SW-PRO", "Smartwatch Pro", DemoCategories.Wearables, 6200, 8999, 0.0012m, 0.2m, 110),
        new("WRB-FB-04", "Fitness Band 4", DemoCategories.Wearables, 1500, 2499, 0.0007m, 0.1m, 240),
        new("WRB-SR-01", "Smart Ring", DemoCategories.Wearables, 9800, 14999, 0.0003m, 0.05m, 20),
        new("WRB-KGW-01", "Kids GPS Watch", DemoCategories.Wearables, 2200, 3499, 0.0009m, 0.15m, 60),
    ];

    public sealed record WarehouseSeed(string Code, string Name, string City, bool IsHub, double Lat, double Lon, int Docks,
        decimal DemandShare, decimal TargetUtilization);

    public static readonly WarehouseSeed[] Warehouses =
    [
        new("CHN-HUB", "Chennai Distribution Hub", "Chennai", true, 12.9675, 79.9419, 16, 0.34m, 0.72m),
        new("BLR-DC", "Bengaluru Regional DC", "Bengaluru", false, 13.0707, 77.7982, 10, 0.30m, 0.68m),
        new("HYD-DC", "Hyderabad Regional DC", "Hyderabad", false, 17.2403, 78.4294, 10, 0.24m, 0.64m),
        new("CBE-DC", "Coimbatore Regional DC", "Coimbatore", false, 11.0510, 77.0844, 6, 0.12m, 0.78m),
    ];

    public sealed record LaneSeed(string From, string To, string Corridor, decimal Km, decimal Hours, decimal Toll);

    /// <summary>Approximate road distances and typical truck transit times.</summary>
    public static readonly LaneSeed[] Lanes =
    [
        new("CHN-HUB", "BLR-DC", "NH48", 346, 7.5m, 1850),
        new("CHN-HUB", "HYD-DC", "NH16 / NH65", 630, 12.5m, 3200),
        new("CHN-HUB", "CBE-DC", "NH48 / NH544", 505, 9.5m, 2600),
        new("BLR-DC", "HYD-DC", "NH44", 575, 10m, 2900),
        new("BLR-DC", "CBE-DC", "NH44 / NH544", 365, 7m, 1600),
    ];

    public sealed record VehicleSeed(string Registration, VehicleType Type, string Home);

    public static readonly VehicleSeed[] Vehicles =
    [
        new("TN-09-AX-4521", VehicleType.Truck32Ft, "CHN-HUB"), new("TN-09-AX-4522", VehicleType.Truck32Ft, "CHN-HUB"),
        new("TN-09-AX-4523", VehicleType.Truck32Ft, "CHN-HUB"), new("TN-09-AX-4524", VehicleType.Truck32Ft, "CHN-HUB"),
        new("TN-09-BK-1180", VehicleType.Truck20Ft, "CHN-HUB"), new("TN-09-BK-1181", VehicleType.Truck20Ft, "CHN-HUB"),
        new("TN-09-BK-1182", VehicleType.Truck20Ft, "CHN-HUB"), new("TN-09-CL-0391", VehicleType.Lcv14Ft, "CHN-HUB"),
        new("KA-53-MD-2207", VehicleType.Truck20Ft, "BLR-DC"), new("KA-53-MD-2208", VehicleType.Truck20Ft, "BLR-DC"),
        new("KA-53-NE-0914", VehicleType.Lcv14Ft, "BLR-DC"),
        new("TS-07-UF-6630", VehicleType.Truck20Ft, "HYD-DC"), new("TS-07-UG-1452", VehicleType.Lcv14Ft, "HYD-DC"),
        new("TN-37-DW-8815", VehicleType.Truck20Ft, "CBE-DC"), new("TN-37-DX-0207", VehicleType.Lcv14Ft, "CBE-DC"),
    ];

    public static (decimal M3, decimal Kg, decimal CostPerKm) Spec(VehicleType t) => t switch
    {
        VehicleType.Truck32Ft => (62m, 15000m, 54m),
        VehicleType.Truck20Ft => (33m, 7000m, 39m),
        _ => (18m, 2500m, 24m),
    };

    /// <summary>Fictional suppliers. Reliability is hidden from buyers; they see only the on-time record it produces.</summary>
    public sealed record SupplierSeed(string Code, string Name, string City, double Lat, double Lon, string[] Categories, int LeadDays,
        decimal PriceIndex, decimal Reliability);

    public static readonly SupplierSeed[] Suppliers =
    [
        new("KVR", "Kaveri Electronics Manufacturing", "Oragadam", 12.8333, 79.9500,
            [DemoCategories.Smartphones, DemoCategories.Audio, DemoCategories.Accessories, DemoCategories.Wearables], 3, 1.00m, 0.93m),
        new("NDI", "Nandi Tech Components", "Bengaluru", 12.9716, 77.5946,
            [DemoCategories.Smartphones, DemoCategories.Laptops, DemoCategories.Wearables, DemoCategories.Networking], 2, 1.04m, 0.96m),
        new("DCN", "Deccan Digital Distributors", "Hyderabad", 17.4065, 78.4772,
            [DemoCategories.Laptops, DemoCategories.Networking, DemoCategories.Accessories], 4, 0.97m, 0.80m),
        new("YMN", "Yamuna Display Systems", "Noida", 28.5355, 77.3910, [DemoCategories.Televisions, DemoCategories.Audio], 6, 0.95m, 0.88m),
        new("SHY", "Sahyadri Appliance Works", "Pune", 18.5204, 73.8567, [DemoCategories.Appliances, DemoCategories.Televisions], 5, 0.99m, 0.92m),
        new("KNK", "Konkan Trade Imports", "Bhiwandi", 19.2813, 73.0483, DemoCategories.All, 8, 0.92m, 0.68m),
    ];

    public sealed record UserSeed(string Email, string DisplayName, string RoleKey);
}
