import { execFileSync } from 'node:child_process';
import { existsSync } from 'node:fs';
import { dirname, join } from 'node:path';

/** The API project, found upwards from wherever the tests run. */
function apiProject(): string {
  for (let dir = process.cwd(); ; dir = dirname(dir)) {
    const project = join(dir, 'backend', 'src', 'Soovioo.Api');
    if (existsSync(project)) {
      return project;
    }
    if (dirname(dir) === dir) {
      throw new Error('backend/src/Soovioo.Api not found');
    }
  }
}

/** A new school with its admin `adminUsername` / `password`, made by the
 * app's command line (`create-school`) — there is no account in the app that
 * founds schools. Uses the API's build and the database it's given
 * (`ConnectionStrings__Default`, as for the running API). */
export function createSchool(school: {
  slug: string;
  name: string;
  password: string;
  adminUsername?: string;
}): { schoolId: number; slug: string } {
  const output = execFileSync(
    'dotnet',
    [
      'run',
      '--no-build',
      '--',
      'create-school',
      '--name',
      school.name,
      '--slug',
      school.slug,
      '--admin-email',
      `spravce@${school.slug}.test`,
      '--admin-last-name',
      'Správce',
      '--admin-username',
      school.adminUsername ?? 'spravce',
      '--admin-password',
      school.password,
    ],
    {
      cwd: apiProject(),
      encoding: 'utf8',
      stdio: ['ignore', 'pipe', 'inherit'],
    },
  );
  const answer = output.trim().split('\n').pop() ?? '';
  return JSON.parse(answer);
}
