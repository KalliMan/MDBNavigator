// The front page's video. The file is in website/public/start/ (MP4, H.264, at most about 10 MB), with a still image as
// its poster. Width and height are the video's own, so the page keeps its place before the video loads.
// tour.mp4 is a scripted, human-paced walk through the app against sample databases on PostgreSQL, MS SQL Server and
// MariaDB (about two minutes, no sound); tools/start-video records it.
export const START_PAGE_VIDEO: { src: string; poster?: string; width: number; height: number } = {
  src: '/start/tour.mp4',
  poster: '/start/tour-poster.jpg',
  width: 1536,
  height: 864,
};

// Oracle at work, on the features page and on its own page: a block of PL/SQL that uses a package, and its output.
export const ORACLE_PICTURE = {
  src: '/start/oracle.png', width: 2080, height: 1170,
  alt: 'An Oracle schema in the tree with its packages, a PL/SQL block in the editor, and the five lines it printed in the Messages tab',
};
