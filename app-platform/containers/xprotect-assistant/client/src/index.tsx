import App from './App';
import ReactDOMClient from 'react-dom/client';
import type { TMfeProps } from '@milestone/one-shell-mfe-contract';

declare const __STANDALONE__: boolean;

// Standalone mode (npm start) runs the page outside Smart Client for development. The shell's functions
// do not exist there; this version does not use them, so empty stand-ins are enough.
if (__STANDALONE__) {
  const root = document.getElementById('root');
  if (root) {
    ReactDOMClient.createRoot(root).render(<App {...({} as TMfeProps<{}>)} />);
  }
}

export default App;
