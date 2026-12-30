// What the browser starts with.
import { StrictMode } from 'react';
import { createRoot, hydrateRoot } from 'react-dom/client';
import { NOT_FOUND, PAGES } from './pages';
import './styles/site.css';

const root = document.getElementById('root')!;
// GitHub Pages serves the front page at /index.html too.
const path = window.location.pathname.replace(/\/index\.html$/, '/');
const page = <StrictMode>{(PAGES.find(p => p.path === path) ?? NOT_FOUND).element}</StrictMode>;
// The dev server's page is still empty; a built one already has its text.
if (root.firstElementChild) hydrateRoot(root, page); else createRoot(root).render(page);
