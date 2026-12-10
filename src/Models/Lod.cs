using System;
using System.Collections.Generic;
using System.Text;

namespace SpaceTraffic.Models;

/// <summary>
/// Strategie nakládky určující, kdy je transportní loď připravena opustit přístav a odletět.
/// </summary>
public enum LoadStrategies
{
    /// <summary>Loď čeká, dokud není naplněna její plná přepravní kapacita.</summary>
    FULL,

    /// <summary>Loď odlétá okamžitě po prvním dnu nakládky, jakmile má alespoň nějaký náklad.</summary>
    IMMEDIATE,

    /// <summary>Loď čeká na naplnění kapacity, nejdéle však po dobu zadaného maximálního počtu dnů.</summary>
    MAX_LOADTIME
}

/// <summary>
/// Aktuální provozní stav transportní lodi ve stavovém automatu simulace.
/// </summary>
public enum LodStav
{
    /// <summary>Loď letí vesmírným prostorem směrem k cílovému tělesu.</summary>
    NA_CESTE,

    /// <summary>Loď je zakotvena u cílového tělesa a vykládá náklad do jeho skladu.</summary>
    VYKLADKA,

    /// <summary>Loď je zakotvena u tělesa a nakládá jednotky ze skladu.</summary>
    NAKLADKA
}

/// <summary>
/// Datový model jedné transportní lodi včetně jejích technických parametrů,
/// aktuálního simulačního stavu, polohy, směru letu a historie aktuální trajektorie.
/// </summary>
public class Lod
{
    /// <summary>Jedinečný název transportní lodi.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Rychlost pohybu lodi ve fyzikálních jednotkách za jeden simulační den.</summary>
    public double Speed { get; set; }

    /// <summary>Název výchozího tělesa (nebo tělesa, u kterého je loď aktuálně zakotvena).</summary>
    public string StartBodyName { get; set; } = string.Empty;

    /// <summary>Maximální počet přepravovaných jednotek nákladu.</summary>
    public int Capacity { get; set; }

    /// <summary>Rychlost nakládky a vykládky (počet jednotek přeložených za jeden simulační den).</summary>
    public int TransferSpeed { get; set; }

    /// <summary>Zvolená strategie rozhodování o odletu při nakládce.</summary>
    public LoadStrategies Strategy { get; set; }

    /// <summary>Maximální doba čekání na naložení ve dnech (využívá se u strategie MAX_LOADTIME).</summary>
    public int MaxLoadTime { get; set; }

    /// <summary>Aktuální množství naložených jednotek na palubě.</summary>
    public int CurrentLoad { get; set; } = 0;

    /// <summary>Název cílového vesmírného tělesa, ke kterému loď aktuálně směřuje.</summary>
    public string TargetBodyName { get; set; } = string.Empty;

    /// <summary>Aktuální provozní stav lodi (let, vykládka, nakládka).</summary>
    public LodStav Stav { get; set; } = LodStav.NAKLADKA;

    /// <summary>Počet simulačních dnů strávených v aktuálním cyklu nakládky.</summary>
    public int DobaCekaniDni { get; set; } = 0;

    /// <summary>Aktuální fyzikální X-ová souřadnice lodi v prostoru soustavy.</summary>
    public double CurrentX { get; set; }

    /// <summary>Aktuální fyzikální Y-ová souřadnice lodi v prostoru soustavy.</summary>
    public double CurrentY { get; set; }

    /// <summary>X-ová složka jednotkového směrového vektoru letu (aktualizuje se 1× za simulační den).</summary>
    public double DirX { get; set; }

    /// <summary>Y-ová složka jednotkového směrového vektoru letu (aktualizuje se 1× za simulační den).</summary>
    public double DirY { get; set; }

    /// <summary>Azimut natočení grafického modelu lodi ve stupních.</summary>
    public double HeadingAngleDeg { get; set; }

    /// <summary>Seznam fyzikálních souřadnic uletěné trasy od bodu odletu po současnost.</summary>
    public List<(double X, double Y)> CurrentTripPath { get; } = new();

    /// <summary>X-ový index poslední navštívené buňky mřížky heat-mapy (prevence duplicitního započítání).</summary>
    public int LastGridX { get; set; } = -1;

    /// <summary>Y-ový index poslední navštívené buňky mřížky heat-mapy (prevence duplicitního započítání).</summary>
    public int LastGridY { get; set; } = -1;
}