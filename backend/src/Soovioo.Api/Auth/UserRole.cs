namespace Soovioo.Api.Auth;

/// <summary>The built-in roles (<see cref="Role.BuiltIn"/>) — every school
/// has these four, plus any of its own.</summary>
public enum UserRole
{
    /// <summary>Manages one School: users, roles, classes, subjects, settings.</summary>
    Admin,
    Teacher,
    Parent,

    /// <summary>A pupil logging in for themselves. Linked to exactly one
    /// <see cref="Evidence.StudentProfile"/> through its Person.</summary>
    Student,
}
