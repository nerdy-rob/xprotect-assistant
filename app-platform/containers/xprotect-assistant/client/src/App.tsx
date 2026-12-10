import React from 'react';
import {
  Alert,
  Box,
  Button,
  CssBaseline,
  LinearProgress,
  Stack,
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableRow,
  TextField,
  ThemeProvider,
  Typography,
} from '@mui/material';
import { darkTheme } from '@milestone/milestone-theme';
import type { TMfeProps } from '@milestone/one-shell-mfe-contract';
import { ask, listReports, runReport } from './api';
import type { ReportInfo, ReportResult } from './api';

type Entry = { question: string; result?: ReportResult; error?: string };

const ResultView: React.FC<{ result: ReportResult }> = ({ result }) => {
  const max = result.chart ? Math.max(1, ...result.chart.items.map((i) => i.value)) : 1;
  return (
    <Stack spacing={1}>
      {result.answer && <Typography variant="body2">{result.answer}</Typography>}
      {result.summary && <Typography variant="body2">{result.summary}</Typography>}
      {result.columns && result.rows && result.rows.length > 0 && (
        <Box sx={{ overflow: 'auto', maxHeight: 360 }}>
          <Table size="small" stickyHeader>
            <TableHead>
              <TableRow>
                {result.columns.map((c) => (
                  <TableCell key={c}>{c}</TableCell>
                ))}
              </TableRow>
            </TableHead>
            <TableBody>
              {result.rows.map((row, i) => (
                <TableRow key={i}>
                  {row.map((cell, j) => (
                    <TableCell key={j}>{cell}</TableCell>
                  ))}
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </Box>
      )}
      {result.chart && result.chart.items.length > 0 && (
        <Box>
          <Typography variant="body2" sx={{ fontWeight: 600 }}>
            {result.chart.title}
          </Typography>
          {result.chart.items.map((item) => (
            <Stack key={item.label} direction="row" spacing={1} alignItems="center">
              <Box sx={{ width: 160 }}>{item.label}</Box>
              <Box sx={{ flex: 1 }}>
                <Box sx={{ height: 10, width: `${(100 * item.value) / max}%`, bgcolor: 'primary.main', borderRadius: 1 }} />
              </Box>
              <Box sx={{ width: 90, textAlign: 'right' }}>
                {item.value} {result.chart?.unit}
              </Box>
            </Stack>
          ))}
        </Box>
      )}
    </Stack>
  );
};

// TMfeProps is passed in by the Smart Client shell. This version needs none of it yet.
const App: React.FC<TMfeProps<{}>> = () => {
  const [reports, setReports] = React.useState<ReportInfo[]>([]);
  const [entries, setEntries] = React.useState<Entry[]>([]);
  const [text, setText] = React.useState('');
  const [busy, setBusy] = React.useState(false);

  React.useEffect(() => {
    listReports().then(setReports).catch(() => setReports([]));
  }, []);

  const run = async (question: string, work: () => Promise<ReportResult>) => {
    setBusy(true);
    try {
      const result = await work();
      setEntries((e) => [{ question, result }, ...e]);
    } catch (err) {
      setEntries((e) => [{ question, error: (err as Error).message }, ...e]);
    } finally {
      setBusy(false);
    }
  };

  const send = () => {
    const q = text.trim();
    if (!q || busy) return;
    setText('');
    run(q, () => ask(q));
  };

  return (
    <ThemeProvider theme={darkTheme}>
      <CssBaseline />
      <Stack spacing={2} sx={{ p: 2, maxWidth: 1000 }}>
        <Typography variant="h6">XProtect Assistant</Typography>
        <Typography variant="body2">
          Ask about your system in plain English. Answers come from read-only reports, run with your own
          Smart Client sign-in.
        </Typography>
        <Stack direction="row" spacing={1}>
          <TextField
            fullWidth
            size="small"
            placeholder="For example: which cameras are on each recording server"
            value={text}
            onChange={(e: { target: { value: string } }) => setText(e.target.value)}
            onKeyDown={(e: { key: string }) => {
              if (e.key === 'Enter') send();
            }}
          />
          <Button variant="contained" onClick={send} disabled={busy || !text.trim()}>
            Ask
          </Button>
        </Stack>
        <Stack direction="row" spacing={1} sx={{ flexWrap: 'wrap' }}>
          {reports.map((r) => (
            <Button key={r.id} size="small" variant="outlined" disabled={busy} onClick={() => run(r.label, () => runReport(r.id))}>
              {r.label}
            </Button>
          ))}
        </Stack>
        {busy && <LinearProgress />}
        {entries.map((entry, i) => (
          <Box key={entries.length - i} sx={{ borderTop: 1, borderColor: 'divider', pt: 1 }}>
            <Typography variant="body2" sx={{ fontWeight: 600, mb: 1 }}>
              {entry.question}
            </Typography>
            {entry.error ? <Alert severity="error">{entry.error}</Alert> : entry.result && <ResultView result={entry.result} />}
          </Box>
        ))}
      </Stack>
    </ThemeProvider>
  );
};

export default App;
