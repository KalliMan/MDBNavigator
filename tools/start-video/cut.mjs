// Frames to a movie, a poster and a sheet of stills to look at: node cut.mjs ai|slow|copy|convert [--install]
// --install also copies the movie and its poster into website/public/start/.
// cues.json, next to the frames, holds the moments the scene named (seconds, the frames' own clock):
//   start          the movie begins here
//   wait, waited   the AI service is answering, or the slow query is running: however long it took, the movie shows WAIT seconds of it
//   poster         the still picture before the movie plays
import fs from 'node:fs'; import path from 'node:path'; import { START_MEDIA, ffmpeg, run, workPath } from './common.mjs';
const SPEED = Number(process.env.SPEED ?? 1.25), WAIT = 1.2, LAST = 1.5;
const m = process.argv[2], dir = workPath(`frames-${m}`);
const read = name => JSON.parse(fs.readFileSync(path.join(dir, name), 'utf8'));
const cues = read('cues.json'), at = name => cues.find(c => c.cue === name)?.t;
const all = read('log.json');
const start = at('start') ?? all[0].t, wait = at('wait'), waited = at('waited');
// A moment of the take, in seconds of the movie.
const played = t => {
  const cut = wait === undefined ? 0 : Math.max(0, waited - wait - WAIT * SPEED);
  const lost = !cut || t <= wait ? 0 : t >= waited ? cut : cut * (t - wait) / (waited - wait);
  return (t - start - lost) / SPEED;
};
const first = Math.max(0, all.findLastIndex(f => f.t <= start));
const log = all.slice(first).map(f => ({ file: f.file, at: Math.max(0, played(f.t)) }));
let list = 'ffconcat version 1.0\n';
log.forEach((f, i) => { list += `file ${f.file}\nduration ${Math.max(i + 1 < log.length ? log[i + 1].at - f.at : LAST, 0.001).toFixed(4)}\n`; });
fs.writeFileSync(path.join(dir, 'list.txt'), list + `file ${log.at(-1).file}\n`);
const total = log.at(-1).at + LAST;   // the list names the last frame twice (concat needs it), so the length is set
const ff = ffmpeg(), out = workPath(`movie-${m}.mp4`), poster = at('poster');
run(ff, ['-y', '-loglevel', 'error', '-f', 'concat', '-safe', '0', '-i', path.join(dir, 'list.txt'), '-vf', 'fps=30,format=yuv420p', '-c:v', 'libx264', '-preset', 'slow', '-crf', process.env.CRF ?? '22', '-tune', 'stillimage', '-movflags', '+faststart', '-an', '-t', total.toFixed(2), out]);
run(ff, ['-y', '-loglevel', 'error', ...(poster === undefined ? ['-sseof', '-1'] : ['-ss', played(poster).toFixed(2)]), '-i', out, '-frames:v', '1', '-q:v', '3', workPath(`movie-${m}-poster.jpg`)]);
run(ff, ['-y', '-loglevel', 'error', '-i', out, '-vf', 'fps=2,scale=480:-1,tile=5x7', '-frames:v', '1', workPath(`sheet-${m}.jpg`)]);
console.log(m, `${(fs.statSync(out).size / 1024).toFixed(0)} KB, ${total.toFixed(1)} s`, wait === undefined ? '' : `(waited ${(waited - wait).toFixed(1)} s, shown ${(played(waited) - played(wait)).toFixed(1)} s)`);
if (process.argv.includes('--install')) {
  for (const file of [`movie-${m}.mp4`, `movie-${m}-poster.jpg`]) fs.copyFileSync(workPath(file), path.join(START_MEDIA, file));
  console.log(`Copied into ${START_MEDIA}.`);
}
