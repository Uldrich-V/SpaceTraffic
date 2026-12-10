using System;
using System.Collections.Generic;
using System.Text;

namespace SpaceTraffic.Models;

// Směrovací pravidlo pro odlet lodě mezi dvěma tělesy
public class Destinace
{
    public string Source { get; set; } = string.Empty;
    public string Target { get; set; } = string.Empty;
    public int Probability { get; set; }
}
