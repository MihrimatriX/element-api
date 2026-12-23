using System.Text.Json.Nodes;

namespace Element.Science.Catalog;

/// <summary>
/// A number every record can have. The key is what callers write in sort, in &lt;key&gt;_min / &lt;key&gt;_max and in /properties/{key};
/// the path is where the snapshot keeps it. Unit and name are filled for elements only, because /properties covers elements only.
/// </summary>
public sealed record NumericProperty(string Key, string Path, string? Unit = null, LocalName? Name = null)
{
    /// <summary>Element properties. A key without any value in the snapshot is not offered; see <see cref="ScientificCatalog.Properties"/>.</summary>
    public static readonly NumericProperty[] ForElements =
    [
        new("atomic_number", "atomic_number", null, new("Atom numarası", "Atomic number")),
        new("atomic_mass", "atomic_properties.atomic_mass", "u", new("Atom kütlesi", "Atomic mass")),
        new("electronegativity", "atomic_properties.electronegativity.pauling", null, new("Elektronegatiflik (Pauling)", "Electronegativity (Pauling)")),
        new("first_ionization_energy", "atomic_properties.ionization_energies_kj_mol", "kJ/mol", new("Birinci iyonlaşma enerjisi", "First ionization energy")),
        new("electron_affinity", "atomic_properties.electron_affinity_kj_mol", "kJ/mol", new("Elektron ilgisi", "Electron affinity")),
        new("atomic_radius", "atomic_properties.radii_pm.atomic_empirical", "pm", new("Atom yarıçapı (deneysel)", "Atomic radius (empirical)")),
        new("covalent_radius", "atomic_properties.radii_pm.covalent_single_bond", "pm", new("Kovalent yarıçap (tek bağ)", "Covalent radius (single bond)")),
        new("van_der_waals_radius", "atomic_properties.radii_pm.van_der_waals", "pm", new("Van der Waals yarıçapı", "Van der Waals radius")),
        new("melting_point", "thermodynamic_properties.melting_point.k", "K", new("Erime noktası", "Melting point")),
        new("boiling_point", "thermodynamic_properties.boiling_point.k", "K", new("Kaynama noktası", "Boiling point")),
        new("density", "thermodynamic_properties.density_g_cm3.reported", "g/cm³", new("Yoğunluk", "Density")),
        new("fusion_enthalpy", "thermodynamic_properties.enthalpy_of_fusion_kj_mol", "kJ/mol", new("Erime entalpisi", "Enthalpy of fusion")),
        new("vaporization_enthalpy", "thermodynamic_properties.enthalpy_of_vaporization_kj_mol", "kJ/mol", new("Buharlaşma entalpisi", "Enthalpy of vaporization")),
        new("specific_heat", "thermodynamic_properties.specific_heat_capacity_j_g_k", "J/(g·K)", new("Özgül ısı kapasitesi", "Specific heat capacity")),
        new("molar_heat_capacity", "thermodynamic_properties.molar_heat_capacity_j_mol_k", "J/(mol·K)", new("Molar ısı kapasitesi", "Molar heat capacity")),
        new("thermal_conductivity", "electromagnetic_and_optical.thermal_conductivity_w_m_k", "W/(m·K)", new("Isıl iletkenlik", "Thermal conductivity")),
        new("bulk_modulus", "mechanical_properties.bulk_modulus_gpa", "GPa", new("Hacim modülü", "Bulk modulus")),
        new("youngs_modulus", "mechanical_properties.youngs_modulus_gpa", "GPa", new("Young modülü", "Young's modulus")),
        new("shear_modulus", "mechanical_properties.shear_modulus_gpa", "GPa", new("Kayma modülü", "Shear modulus")),
        new("crust_abundance", "abundance.crust_mg_kg", "mg/kg", new("Yer kabuğundaki bolluk", "Abundance in the Earth's crust")),
        new("ocean_abundance", "abundance.ocean_mg_l", "mg/L", new("Okyanustaki bolluk", "Abundance in the ocean")),
        new("discovered_year", "history.discovered_year", null, new("Keşif yılı", "Year of discovery")),
    ];

    /// <summary>Compound properties, for sort and ranges.</summary>
    public static readonly NumericProperty[] ForCompounds =
    [
        new("molecular_weight", "molecular_properties.molecular_weight_g_mol"),
        new("exact_mass", "molecular_properties.exact_mass_da"),
        new("xlogp", "molecular_properties.xlogp"),
        new("polar_surface_area", "molecular_properties.topological_polar_surface_area_a2"),
        new("hydrogen_bond_donors", "molecular_properties.hydrogen_bond_donors"),
        new("hydrogen_bond_acceptors", "molecular_properties.hydrogen_bond_acceptors"),
        new("rotatable_bonds", "molecular_properties.rotatable_bonds"),
        new("complexity", "molecular_properties.complexity"),
        new("formal_charge", "molecular_properties.formal_charge"),
    ];

    /// <summary>The number exactly as the snapshot spells it, or null. A list (the ionization energies) counts by its first item.</summary>
    public JsonNode? Node(JsonObject record)
    {
        var node = RecordPath.At(record, Path);
        return node is JsonArray list ? list.FirstOrDefault() : node;
    }

    /// <summary>The number, or null when this record has none.</summary>
    public double? Value(JsonObject record) => Node(record)?.GetValue<double>();
}
