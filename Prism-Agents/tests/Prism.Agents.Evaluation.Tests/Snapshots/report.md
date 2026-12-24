# Evaluation of `support` on `orders`

Score **0.5333**: 2 of 5 case(s) passed. Execution `snapshot`, 2026-12-01T09:00:00Z.

Usage: 9 step(s), 1490 input and 1065 output token(s), cost 0.0362 USD.

## Metrics

| Metric | Cases | Passed | Score |
|---|---:|---:|---:|
| End reason | 5 | 4 | 0.8000 |
| Tools called | 2 | 1 | 0.5000 |
| Tool order | 2 | 1 | 0.5000 |
| Output contains | 2 | 1 | 0.5000 |
| Output matches | 1 | 1 | 1.0000 |
| Cost within bound | 2 | 1 | 0.5000 |
| Steps within bound | 2 | 1 | 0.5000 |
| Tokens within bound | 2 | 1 | 0.5000 |
| Output equals | 1 | 1 | 1.0000 |
| Output schema | 2 | 1 | 0.5000 |

## Cases

| Case | Tags | End | Score | Steps | Tokens | Cost |
|---|---|---|---:|---:|---:|---:|
| refund | refunds | Completed (Completed) | 1.0000 | 3 | 330 | 0.0036 |
| wrong-order | refunds | Completed (Completed) | 0.3333 | 3 | 165 | 0.0018 |
| json | json | Completed (Completed) | 1.0000 | 1 | 30 | 0.0004 |
| bad-json | json | Completed (Completed) | 0.0000 | 1 | 30 | 0.0004 |
| costly |  | Completed (Completed) | 0.3333 | 1 | 2000 | 0.03 |

## Failures

### wrong-order

- **Tools called**: Expected 'refund_order' not to be called; called: refund_order, find_order.
- **Tool order**: Expected first calls in the order find_order, refund_order; called: refund_order, find_order.
- **Output contains**: The answer does not contain "refunded"; it was "Done.".
- **Steps within bound**: 3 step(s); at most 2 allowed.

### bad-json

- **End reason**: Expected Failed; ended Completed (Completed).
- **Output schema**: The output does not match the schema: '/status' is required. '/order' must be string.

### costly

- **Cost within bound**: Cost 0.03 USD; at most 0.00001 allowed.
- **Tokens within bound**: 2000 token(s); at most 100 allowed.
