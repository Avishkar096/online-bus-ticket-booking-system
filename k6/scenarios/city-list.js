// Baseline/floor-latency scenario — anonymous, trivial payload, no other dependencies.
// Run: k6 run k6/scenarios/city-list.js -e BASE_URL=https://localhost:7174
import http from 'k6/http';
import { check } from 'k6';

export const options = {
  vus: 20,                     // 20 virtual users send requests simultaneously.
  duration: '30s',            // keep sending requests for 30 seconds.
  thresholds: {    //p(99)<800 means 99% of requests must finish within 800 ms
    http_req_duration: ['p(95)<300', 'p(99)<800'], // p(95)<300 mean 95% of all requests must complete in less than 300 milliseconds.
    http_req_failed: ['rate<0.01'], // means only 0.01% of requests are allowed to fail.
  },
};

const BASE_URL = __ENV.BASE_URL || 'http://localhost:5084';

export default function () {
  const res = http.get(`${BASE_URL}/api/v1/cities`);
  check(res, {
    'status is 200': (r) => r.status === 200,
    'body is an array': (r) => Array.isArray(JSON.parse(r.body)),
  });
}
