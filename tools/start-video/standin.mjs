// Stand-in for the AI service, to try the filming scripts without one (node api.mjs --standin): prepared answers to the
// two questions the movies ask. A movie filmed against it never goes on the page.
import http from 'node:http';
const query = `select c.first_name, c.last_name,
       sum(p.amount) as total
from customer c
join payment p on p.customer_id = c.customer_id
group by c.customer_id
order by total desc
limit 5;`;
const routine = `create function public.top_customers(count integer)
returns table (first_name text, last_name text, total numeric)
language sql
as $$
    -- The customers who paid the most.
    select c.first_name, c.last_name, sum(p.amount) as total
    from customer c
    join payment p on p.customer_id = c.customer_id
    group by c.customer_id, c.first_name, c.last_name
    order by total desc
    limit top_customers.count;
$$;`;
http.createServer((req, res) => {
  let body = ''; req.on('data', d => { body += d; });
  req.on('end', () => {
    const converts = body.includes('END OF ANSWER');
    const content = converts ? '```sql\n' + routine + '\n```\nCHECKS:\n- None\nEND OF ANSWER' : '```sql\n' + query + '\n```';
    setTimeout(() => { res.setHeader('Content-Type', 'application/json');
      res.end(JSON.stringify({ choices: [{ message: { role: 'assistant', content }, finish_reason: 'stop' }], usage: { prompt_tokens: 0, completion_tokens: 0 } })); }, converts ? 2800 : 2200);
  });
}).listen(5197, '127.0.0.1');
console.log('Stand-in on http://127.0.0.1:5197. Ctrl+C stops it.');
