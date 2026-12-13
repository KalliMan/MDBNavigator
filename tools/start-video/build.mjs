// Builds the API into work/build and puts the production UI into its wwwroot, so one process serves both, as in the
// Docker image. The API's own bin/ is left alone: Visual Studio usually has it locked.
import fs from 'node:fs';
import path from 'node:path';
import { BUILD, REPO, UI, run, shell } from './common.mjs';

run('dotnet', ['build', path.join(REPO, 'src', 'MDBNavigator.API', 'MDBNavigator.API.csproj'), '-o', BUILD]);
shell('npm run build', { cwd: UI });

const wwwroot = path.join(BUILD, 'wwwroot');
fs.rmSync(wwwroot, { recursive: true, force: true });
fs.cpSync(path.join(UI, 'dist'), wwwroot, { recursive: true });
console.log(`Built into ${BUILD}.`);
