using System.Collections.Generic;
using HorseRacingML.Data;
using Xunit;

namespace HorseRacingML.Tests
{
    public class PersonNameMatcherTests
    {
        [Theory]
        [InlineData("Patrick Neville", "P Neville", true)]
        [InlineData("Kevin Philippart de Foy", "K P De Foy", true)]
        [InlineData("Conor David Maxwell", "Conor Maxwell", true)]
        [InlineData("Bernard Martin Crowley", "Bernard Crowley", true)]
        [InlineData("Ms Claire O'Connell", "Ms Claire OConnell", true)]
        [InlineData("Miss Ellie Callwood", "Ms Ellie Callwood", true)]
        [InlineData("Patrick T. Foley", "P T Foley", true)]
        [InlineData("Susan Gardner", "Sue Gardner", true)]
        [InlineData("R.W. Barron", "R.J. Barron", false)]
        [InlineData("J.I. Stokes", "J.A. Stokes", false)]
        [InlineData("John Smith", "James Smith", false)]
        [InlineData("Patrick Neville", "S Neville", false)]
        public void AliasNamesMatchOnlyWhenInitialsAndSurnameAgree(
            string left,
            string right,
            bool expected)
        {
            bool actual = PersonNameMatcher.AreCompatible(
                PersonNameMatcher.Parse(left),
                PersonNameMatcher.Parse(right));

            Assert.Equal(expected, actual);
        }

        [Fact]
        public void ResolvePrefersActiveHistoryOverStaleExactDuplicate()
        {
            var candidates = new List<PersonCandidate>
            {
                new(845, "P Neville", PersonNameMatcher.Parse("P Neville")),
                new(9999, "Patrick Neville", PersonNameMatcher.Parse("Patrick Neville"))
            };
            var active = new HashSet<short> { 845 };

            short? resolved = PersonNameMatcher.Resolve(
                PersonNameMatcher.Parse("Patrick Neville"),
                candidates,
                active);

            Assert.Equal((short)845, resolved);
        }

        [Fact]
        public void ResolveDoesNotGuessBetweenMultipleActiveAliases()
        {
            var candidates = new List<PersonCandidate>
            {
                new(1065, "C Johnston", PersonNameMatcher.Parse("C Johnston")),
                new(1236, "C & M Johnston", PersonNameMatcher.Parse("C & M Johnston"))
            };
            var active = new HashSet<short> { 1065, 1236 };

            short? resolved = PersonNameMatcher.Resolve(
                PersonNameMatcher.Parse("Charlie Johnston"),
                candidates,
                active);

            Assert.Null(resolved);
        }
    }
}
