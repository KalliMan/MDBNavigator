// The start page's video. Put the file in public/start/ (MP4, H.264, at most about 10 MB: it ships inside the Docker
// image), then set src (and poster, a still image, optional). Width and height are the video's own, so the page
// keeps its place before the video loads. Null: the page shows the application screenshot in its place.
// tour.mp4 is a scripted, human-paced walk through the app against sample databases on PostgreSQL, MS SQL Server and
// MariaDB (about two minutes, no sound); tools/start-video records it.
export const START_PAGE_VIDEO: { src: string; poster?: string; width: number; height: number } | null = {
  src: '/start/tour.mp4',
  poster: '/start/tour-poster.jpg',
  width: 1536,
  height: 864,
};
