using Soovioo.Api.Auth;

namespace Soovioo.Api.Tests;

internal class FakeCurrentSchoolContext(int? schoolId) : ICurrentSchoolContext
{
    public int? SchoolId { get; } = schoolId;
}
