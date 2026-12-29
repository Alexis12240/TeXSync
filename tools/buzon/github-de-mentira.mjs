// El segundo argumento es el día en que vence su llave (AAAA-MM-DD).
// Un GitHub de mentira para probar el buzón sin mandar nada: guarda los issues en la memoria y los enseña en GET /.
import { createServer } from 'node:http';

const issues = [];
const expires = process.argv[3];
createServer((request, response) => {
  let text = '';
  request.on('data', (part) => (text += part));
  request.on('end', () => {
    const answer = (status, content) => response.writeHead(status, { 'content-type': 'application/json', ...(expires && { 'github-authentication-token-expiration': `${expires} 06:00:00 UTC` }) }).end(JSON.stringify(content));
    const number = Number(request.url.match(/^\/repos\/[^/]+\/[^/]+\/issues(?:\/(\d+))?$/)?.[1] ?? 0);
    if (request.method === 'GET') return answer(200, issues);
    if (request.headers.authorization !== 'Bearer de-mentira') return answer(401, {});
    if (request.method === 'POST') {
      issues.push({ number: issues.length + 1, state: 'open', ...JSON.parse(text) });
      return answer(201, issues.at(-1));
    }

    const issue = issues[number - 1];
    return issue ? answer(200, Object.assign(issue, JSON.parse(text))) : answer(404, {});
  });
}).listen(Number(process.argv[2] ?? 8791), '127.0.0.1');
