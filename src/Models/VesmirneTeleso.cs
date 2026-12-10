using System;
using System.Collections.Generic;
using System.Text;

namespace SpaceTraffic.Models;

// Datový model vesmírného tělesa, jeho oběžné dráhy a skladu
public class VesmirneTeleso
{
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public double Size { get; set; }

    public string ParentName { get; set; } = string.Empty;
    public double OrbitRadius { get; set; }
    public double InitialAngle { get; set; }
    public double AngularSpeed { get; set; }

    // Sklad a denní produkce
    public int Warehouse { get; set; }
    public int ProdMin { get; set; }
    public int ProdMax { get; set; }
    public int MaxObservedWarehouse { get; set; }

    // Historie skladu (Den, Jednotky) pro vykreslení grafu
    public List<(int Day, int Warehouse)> WarehouseHistory { get; } = new();
}