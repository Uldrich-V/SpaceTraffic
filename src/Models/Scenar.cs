using System;
using System.Collections.Generic;
using System.Text;

namespace SpaceTraffic.Models;

// Kontejner pro načtená data scénáře (tělesa, destinace, lodě)
public class Scenar
{
    public List<VesmirneTeleso> Bodies { get; set; } = new();
    public List<Destinace> Destinations { get; set; } = new();
    public List<Lod> Ships { get; set; } = new();
}
