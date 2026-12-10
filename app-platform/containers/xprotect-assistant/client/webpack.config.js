// Builds the microfrontend. `npm run build:federation` makes remote-entry.js for Smart Client;
// `npm start` runs the page on its own for development (no Smart Client, so no session token: set
// ACCESS_TOKEN to a token from the XProtect identity provider to test against a real system).
import path from 'path';
import { fileURLToPath } from 'url';
import webpack from 'webpack';
import HtmlWebpackPlugin from 'html-webpack-plugin';
import CopyPlugin from 'copy-webpack-plugin';

const here = path.dirname(fileURLToPath(import.meta.url));
const backend = process.env.BACKEND_URL || 'http://localhost:8080';
const token = process.env.ACCESS_TOKEN;

// Libraries Smart Client already has: use its copies, whatever version it offers.
const fromShell = (names) => Object.fromEntries(names.map((n) => [n, { singleton: true, requiredVersion: false }]));

export default (env = {}, argv = {}) => {
  const standalone = Object.prototype.hasOwnProperty.call(env, 'standalone');
  return {
    entry: './src/index.tsx',
    mode: argv.mode || 'development',
    output: {
      path: path.resolve(here, 'dist'),
      clean: true,
      publicPath: 'auto',
      chunkFilename: '[id].[contenthash:8].js',
    },
    resolve: { extensions: ['.ts', '.tsx', '.js'] },
    module: {
      rules: [
        { test: /\.tsx?$/, exclude: /node_modules/, use: { loader: 'ts-loader', options: { transpileOnly: true } } },
      ],
    },
    devServer: {
      port: 3003,
      historyApiFallback: true,
      proxy: [{
        context: ['/api'],
        target: backend,
        changeOrigin: true,
        ...(token ? { headers: { Authorization: `Bearer ${token}` } } : {}),
      }],
    },
    plugins: [
      new HtmlWebpackPlugin({ template: './public/index.html', inject: 'body' }),
      new CopyPlugin({ patterns: [{ from: 'public', to: '', globOptions: { ignore: ['**/index.html'] } }] }),
      new webpack.DefinePlugin({ __STANDALONE__: JSON.stringify(standalone) }),
      ...(standalone ? [] : [new webpack.container.ModuleFederationPlugin({
        name: 'xpa_assistant',
        filename: 'remote-entry.js',
        exposes: { './App': './src/App.tsx' },
        shared: fromShell(['react', 'react-dom', '@mui/material', '@mui/system',
          '@milestone/one-shell-mfe-contract', '@milestone/milestone-theme', '@milestone/ui-assets']),
      })]),
    ],
  };
};
