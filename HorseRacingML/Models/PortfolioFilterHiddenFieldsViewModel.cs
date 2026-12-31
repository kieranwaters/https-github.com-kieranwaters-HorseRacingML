using System.Collections.Generic;

namespace HorseRacingML.Models
{
    /// <summary>
    /// Model for the shared hidden-input partial that round-trips the
    /// individual legs of a combined (union) filter through MVC model binding.
    /// </summary>
    public sealed class PortfolioFilterHiddenFieldsViewModel
    {
        public string Prefix { get; set; } = "PortfolioFilters";
        public IReadOnlyList<SimulatorFilterRequest> Filters { get; set; } =
            System.Array.Empty<SimulatorFilterRequest>();
    }
}
