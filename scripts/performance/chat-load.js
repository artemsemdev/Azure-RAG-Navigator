import http from 'k6/http';
import { sleep } from 'k6';
import { Counter, Rate, Trend } from 'k6/metrics';
import exec from 'k6/execution';

const origin = __ENV.RAGNAV_LOCAL_URL || 'http://127.0.0.1:5080';
if (!/^http:\/\/127\.0\.0\.1:[1-9][0-9]{0,4}$/.test(origin)) {
  throw new Error('Use an HTTP address bound to the local IPv4 loopback interface.');
}

const fixtureCookies = __ENV.RAGNAV_BENCH_COOKIE_FILE
  ? JSON.parse(open(__ENV.RAGNAV_BENCH_COOKIE_FILE))
  : [];
const virtualUsers = Number(__ENV.RAGNAV_TEST_VUS || 20);
if (!Number.isInteger(virtualUsers) || virtualUsers < 1) {
  throw new Error('The virtual-user count must be a positive integer.');
}
if (virtualUsers > 1 && new Set(fixtureCookies).size < virtualUsers) {
  throw new Error('Supply one distinct local Reader session per virtual user.');
}
const questions = open('../../evals/datasets/golden.jsonl')
  .trim().split('\n').map((line) => JSON.parse(line))
  .filter((record) => record.legacy_retrieval)
  .map((record) => record.question);

export const options = {
  scenarios: {
    chat: {
      executor: 'constant-vus',
      vus: virtualUsers,
      duration: __ENV.RAGNAV_TEST_DURATION || '10m',
      gracefulStop: '120s',
    },
  },
  summaryTrendStats: ['avg', 'min', 'med', 'p(95)', 'max', 'count'],
  thresholds: {
    chat_first_token_ms: ['p(95)<2000'],
    chat_full_answer_ms: ['p(95)<8000'],
    chat_errors: ['rate<0.01'],
    chat_token_samples: ['count>0'],
  },
};

const tokenSamples = new Counter('chat_token_samples');
const firstToken = new Trend('chat_first_token_ms', true);
const fullAnswer = new Trend('chat_full_answer_ms', true);
const nodeTime = new Trend('chat_node_ms', true);
const failed = new Rate('chat_errors');
const outcome = new Counter('chat_outcome');
const promptTokens = new Counter('chat_input_tokens');
const completionTokens = new Counter('chat_output_tokens');
const tierTokens = new Counter('chat_tier_tokens');

function backoff(response) {
  const wait = response.status === 429 ? Number(response.headers['Retry-After']) : 1;
  sleep(Number.isFinite(wait) && wait > 0 ? Math.min(wait, 60) : 1);
}

export default function () {
  const user = fixtureCookies[exec.vu.idInTest - 1];
  const headers = { Origin: origin };
  if (user) headers.Cookie = user;
  const thread = http.post(`${origin}/api/threads`, null, {
    headers,
    redirects: 0,
    timeout: '10s',
    tags: { name: 'create_thread' },
  });
  if (thread.status !== 201) {
    failed.add(true);
    outcome.add(1, { result: `thread_http_${thread.status}` });
    backoff(thread);
    return;
  }

  const url = `${origin}/api/threads/${thread.json('threadId')}/messages/stream`;
  const question = questions[exec.scenario.iterationInInstance % questions.length];
  const started = Date.now();
  const response = http.post(url, JSON.stringify({ question }), {
    headers: { ...headers, Accept: 'text/event-stream', 'Content-Type': 'application/json' },
    timeout: '115s',
    redirects: 0,
    tags: { name: 'chat_stream' },
  });
  const elapsed = Date.now() - started;
  let first = null;
  let result = response.status === 200 ? 'stream_incomplete' : `stream_http_${response.status}`;
  if (response.status === 200) {
    for (const line of response.body.split('\n')) {
      if (!line.startsWith('data: ')) continue;
      const event = JSON.parse(line.slice(6));
      switch (event.type) {
        case 'token':
          first ??= Math.max(0, Date.parse(event.ts) - started);
          break;
        case 'node.completed':
          nodeTime.add(event.data.durationMs, { node: event.data.node });
          break;
        case 'run.completed': {
          result = event.data.disposition || 'completed';
          fullAnswer.add(elapsed);
          if (first !== null) {
            firstToken.add(first);
            tokenSamples.add(1);
          }
          const usage = event.data.usage;
          promptTokens.add(usage.inputTokens);
          completionTokens.add(usage.outputTokens);
          for (const [tier, counts] of Object.entries(usage.tiers || {})) {
            tierTokens.add(counts.inputTokens, { tier, direction: 'input' });
            tierTokens.add(counts.outputTokens, { tier, direction: 'output' });
          }
          break;
        }
        case 'run.failed':
          result = `run_failed_${event.data.code || 'unknown'}`;
          break;
      }
    }
  }

  failed.add(result === 'stream_incomplete'
    || result.startsWith('run_failed_') || result.startsWith('stream_http_'));
  outcome.add(1, { result });
  backoff(response);
}

export function handleSummary(data) {
  const output = __ENV.RAGNAV_SUMMARY || '/tmp/ragnavigator-load-summary.json';
  return { [output]: JSON.stringify(data, null, 2), stdout: JSON.stringify(data.metrics, null, 2) };
}
