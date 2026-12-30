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
