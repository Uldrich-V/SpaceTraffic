using System.Collections.Generic;

namespace SpaceTraffic.Models;

// Reprezentuje vesmírné těleso (hvězdu, planetu, měsíc nebo asteroid), jeho oběžnou dráhu a sklad
public class VesmirneTeleso
{
    // Základní vlastnosti a parametry oběžné dráhy načtené ze scénáře
    public string Type { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ParentName { get; set; } = string.Empty;
    public double OrbitRadius { get; set; }
    public double InitialAngle { get; set; }
    public double AngularSpeed { get; set; }
    public double Size { get; set; }

    // Parametry skladu a denní produkce surovin
    public int Warehouse { get; set; }
    public int ProdMin { get; set; }
    public int ProdMax { get; set; }

    // Nejvyšší dosažený stav skladu (slouží jako horní mez pro grafický ukazatel naplnění)
    public int MaxObservedWarehouse { get; set; } = 100;

    // Časová řada stavu skladu po jednotlivých dnech simulace (pro vykreslení spojnicového grafu)
    public List<(int Day, int Warehouse)> WarehouseHistory { get; set; } = new();
}