import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import { Workspace } from './features/Workspace';
import './theme.css';
createRoot(document.getElementById('root')!).render(<StrictMode><Workspace role="production"/></StrictMode>);
