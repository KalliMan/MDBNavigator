// Turns work/frames/ into the video and its poster.
//   node encode.mjs             work/tour.mp4 and work/tour-poster.jpg
//   node encode.mjs --install   the same, then copies both into mdb-navigator-ui/public/start/
// POSTER_AT=seconds picks the poster frame (default: the ER diagram with film's relations lit and the three servers
// in the tree, in the take of December 2026).
// CRF=n sets the quality (lower is sharper and larger; 20 gave 4.6 MB for 119 s, the page allows about 10 MB).
//
// The screencast sends a frame only when the page changes, each with its time: every frame is shown until the next
// one came, then the whole is resampled to a constant 30 fps.
import fs from 'node:fs';
import path from 'node:path';
import { START_MEDIA, ffmpeg, run, workPath } from './common.mjs';

const frames = workPath('frames');
const log = JSON.parse(fs.readFileSync(path.join(frames, 'log.json'), 'utf8'));
let list = 'ffconcat version 1.0\n';
for (let i = 0; i < log.length; i++) {
  const duration = i + 1 < log.length ? log[i + 1].t - log[i].t : 1.5;   // the last frame is held a moment
  list += `file ${log[i].file}\nduration ${Math.max(duration, 0.001).toFixed(4)}\n`;
}
list += `file ${log.at(-1).file}\n`;   // the concat demuxer ignores the last duration without this
fs.writeFileSync(path.join(frames, 'list.txt'), list);

const ff = ffmpeg();
const raw = workPath('raw.mp4');
const video = workPath('tour.mp4');
const poster = workPath('tour-poster.jpg');

// Near-lossless first, so the poster and later re-encodes start from clean frames.
run(ff, ['-y', '-loglevel', 'error', '-f', 'concat', '-safe', '0', '-i', path.join(frames, 'list.txt'),
  '-vf', 'fps=30,format=yuv420p', '-c:v', 'libx264', '-preset', 'slow', '-crf', '14', raw]);
// stillimage suits a screen recording: large flat areas, sharp text. faststart lets it play before it has all loaded.
run(ff, ['-y', '-loglevel', 'error', '-i', raw, '-c:v', 'libx264', '-preset', 'veryslow', '-crf', process.env.CRF ?? '20',
  '-tune', 'stillimage', '-pix_fmt', 'yuv420p', '-movflags', '+faststart', '-an', video]);
run(ff, ['-y', '-loglevel', 'error', '-ss', process.env.POSTER_AT ?? '89.8', '-i', raw, '-frames:v', '1', '-q:v', '3', poster]);

const mb = bytes => (bytes / 1024 / 1024).toFixed(1);
console.log(`${video}: ${mb(fs.statSync(video).size)} MB, ${(log.at(-1).t - log[0].t).toFixed(0)} s; poster ${poster}`);

if (process.argv.includes('--install')) {
  fs.copyFileSync(video, path.join(START_MEDIA, 'tour.mp4'));
  fs.copyFileSync(poster, path.join(START_MEDIA, 'tour-poster.jpg'));
  console.log(`Copied into ${START_MEDIA}. If the size changed, update startPageMedia.ts.`);
}
