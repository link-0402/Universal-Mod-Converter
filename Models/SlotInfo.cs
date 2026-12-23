using System;
using System.Collections.Generic;
using UniversalModConverter.Core;

namespace UniversalModConverter.Models;

/// <summary>Identifies an equipment slot using Penumbra/FFXIV naming conventions.</summary>
public enum EquipSlot
{
    Head,
    Body,
    Hands,
    Legs,
    Feet,
    Earring,
    Neck,
    Wrists,
    RingRight,
    RingLeft,
    Facewear,
}

/// <summary>What each slot is called: in the names of model files, in the windows and in the conversion engine.</summary>
public static class SlotInfo
{
    /// <summary>
    /// The slot a model's file name ends in. Facewear shares the "met" suffix with Head; discovery starts
    /// from Head and expands the logical ambiguity using the game catalogs.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, EquipSlot> ReverseMap =
        new Dictionary<string, EquipSlot>(StringComparer.OrdinalIgnoreCase)
        {
            { "met", EquipSlot.Head      },
            { "top", EquipSlot.Body      },
            { "glv", EquipSlot.Hands     },
            { "dwn", EquipSlot.Legs      },
            { "sho", EquipSlot.Feet      },
            { "ear", EquipSlot.Earring   },
            { "nek", EquipSlot.Neck      },
            { "wrs", EquipSlot.Wrists    },
            { "rir", EquipSlot.RingRight },
            { "ril", EquipSlot.RingLeft  },
        };

    /// <summary>Human-readable slot names for UI display.</summary>
    public static readonly IReadOnlyDictionary<EquipSlot, string> DisplayLabelMap =
        new Dictionary<EquipSlot, string>
        {
            { EquipSlot.Head,      "Head"       },
            { EquipSlot.Body,      "Body"       },
            { EquipSlot.Hands,     "Hands"      },
            { EquipSlot.Legs,      "Legs"       },
            { EquipSlot.Feet,      "Feet"       },
            { EquipSlot.Earring,   "Earring"    },
            { EquipSlot.Neck,      "Neck"       },
            { EquipSlot.Wrists,    "Wrists"     },
            { EquipSlot.RingRight, "Ring Right" },
            { EquipSlot.RingLeft,  "Ring Left"  },
            { EquipSlot.Facewear,  "Facewear"   },
        };

    private static readonly HashSet<EquipSlot> _accessories = new()
    {
        EquipSlot.Earring,
        EquipSlot.Neck,
        EquipSlot.Wrists,
        EquipSlot.RingRight,
        EquipSlot.RingLeft,
    };

    public static bool IsAccessory(EquipSlot slot) => _accessories.Contains(slot);

    /// <summary>Maps the UI slot to the conversion engine's slot (facewear is the Glasses slot).</summary>
    public static GearSlot ToGearSlot(EquipSlot slot) => slot switch
    {
        EquipSlot.Head      => GearSlot.Head,
        EquipSlot.Body      => GearSlot.Body,
        EquipSlot.Hands     => GearSlot.Hands,
        EquipSlot.Legs      => GearSlot.Legs,
        EquipSlot.Feet      => GearSlot.Feet,
        EquipSlot.Earring   => GearSlot.Ears,
        EquipSlot.Neck      => GearSlot.Neck,
        EquipSlot.Wrists    => GearSlot.Wrists,
        EquipSlot.RingRight => GearSlot.RFinger,
        EquipSlot.RingLeft  => GearSlot.LFinger,
        EquipSlot.Facewear  => GearSlot.Glasses,
        _ => throw new ArgumentOutOfRangeException(nameof(slot), slot, null),
    };
}
