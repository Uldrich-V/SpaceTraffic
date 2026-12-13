using System.Collections.Generic;

namespace SpaceTraffic.Models;

// Výčet možných provozních stavů transportní lodi během simulace
public enum LodStav
{
    NA_CESTE,   // Loď letí volným prostorem k cílovému tělesu
    VYKLADKA,   // Loď je zakotvena a vykládá náklad do skladu tělesa
    NAKLADKA    // Loď je zakotvena a nakládá suroviny ze skladu tělesa
}

// Výčet strategií rozhodujících o okamžiku odletu lodi ze stanice
public enum LoadStrategies
{
    FULL,           // Loď čeká na úplné naplnění své kapacity
    IMMEDIATE,      // Loď odletí ihned po naložení dostupného zboží (pokud má alespoň 1 kus)
    MAX_LOADTIME    // Loď čeká na naplnění, nejvýše však po dobu MaxLoadTime dnů
}

// Reprezentuje jednu transportní loď, její technické parametry, aktuální polohu a stav nákladu
public class Lod
{
    // Základní parametry načtené ze scénáře
    public string Name { get; set; } = string.Empty;
    public string StartBodyName { get; set; } = string.Empty;
    public int Capacity { get; set; }
    public double Speed { get; set; }
    public int TransferSpeed { get; set; }
    public LoadStrategies Strategy { get; set; }
    public int MaxLoadTime { get; set; }

    // Dynamický stav lodi aktualizovaný během běhu simulace
    public double CurrentX { get; set; }
    public double CurrentY { get; set; }
    public int CurrentLoad { get; set; }
    public string TargetBodyName { get; set; } = string.Empty;
    public LodStav Stav { get; set; } = LodStav.NAKLADKA;
    public int DobaCekaniDni { get; set; } = 0;

    // Jednotkový směrový vektor letu a úhel natočení vektorové ikony lodi (ve stupních)
    public double DirX { get; set; } = 0.0;
    public double DirY { get; set; } = -1.0;
    public double HeadingAngleDeg { get; set; } = 0.0;

    // Seznam bodů uletěné trajektorie v rámci aktuálního letu (pro vykreslení po kliknutí na loď)
    public List<(double X, double Y)> CurrentTripPath { get; set; } = new();

    // Souřadnice poslední započítané buňky mřížky heat-mapy (zabraňuje opakovanému započtení téhož segmentu)
    public int LastGridX { get; set; } = -1;
    public int LastGridY { get; set; } = -1;
}