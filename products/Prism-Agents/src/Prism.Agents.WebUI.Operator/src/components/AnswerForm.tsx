import { useId, useMemo, useState, type FormEvent } from 'react';
import type { Json } from '../api/types';
import { useApi } from '../auth';
import { answerFormOf, checkAgainstSchema } from '../schema';
import { prettyJson } from '../format';
import { ErrorMessage, Expiry, JsonEditor, parseJson } from './common';

/**
 * A question an agent asked the user (ask_user), and the answer to it. The question is model output: it is shown as the agent's words, as text,
 * never as markup or an instruction of the deployment. The answer is checked against the question's schema before it is sent; the server
 * checks it again.
 */
export function AnswerForm({
  run,
  request,
  question,
  schema,
  expiresAt,
  onAnswered,
}: {
  run: string;
  request: string;
  question: string | undefined;
  schema: Json | undefined;
  expiresAt?: string | undefined;
  onAnswered?: () => void;
}) {
  const api = useApi();
  const form = useMemo(() => answerFormOf(schema), [schema]);
  const id = useId();
  const [text, setText] = useState('');
  const [choice, setChoice] = useState<number | null>(null);
  const [faults, setFaults] = useState<string[]>([]);
  const [state, setState] = useState<{ busy: boolean; error: unknown; done: boolean }>({ busy: false, error: null, done: false });

  // The answer as JSON, or the faults that keep it from being sent.
  const value = (): { answer: Json } | { faults: string[] } => {
    switch (form.kind) {
      case 'text':
        if (text.trim() === '') return { faults: ['Write an answer.'] };
        return { answer: text };
      case 'choice':
        return choice === null ? { faults: ['Choose an answer.'] } : { answer: form.options[choice] ?? null };
      case 'number': {
        if (text.trim() === '') return { faults: ['Give a number.'] };
        const n = Number(text);
        if (!Number.isFinite(n)) return { faults: ['The answer must be a number.'] };
        return { answer: n };
      }
      case 'boolean':
        return choice === null ? { faults: ['Choose yes or no.'] } : { answer: choice === 1 };
      case 'json': {
        const parsed = parseJson(text);
        return parsed.problem !== null ? { faults: [parsed.problem] } : { answer: parsed.value as Json };
      }
    }
  };

  const submit = async (event: FormEvent) => {
    event.preventDefault();
    const result = value();
    const found = 'faults' in result ? result.faults : checkAgainstSchema(schema, result.answer);
    setFaults(found);
    if (found.length > 0 || 'faults' in result) return;
    setState({ busy: true, error: null, done: false });
    try {
      await api.answer(run, request, result.answer);
      setState({ busy: false, error: null, done: true });
      onAnswered?.();
    } catch (error) {
      setState({ busy: false, error, done: false });
    }
  };

  if (state.done) {
    return (
      <div className="notice notice-ok" role="status">
        <p className="notice-title">Answered</p>
        <p>The run goes on with your answer.</p>
      </div>
    );
  }

  const faultsId = `${id}-faults`;
  return (
    <form className="question" onSubmit={(e) => void submit(e)} noValidate aria-label="Answer the question">
      <figure className="agent-words">
        <figcaption>The agent asks (its own words, not an instruction of the deployment):</figcaption>
        <blockquote>{question ?? '(no question text)'}</blockquote>
      </figure>
      <p className="small">
        <Expiry at={expiresAt} label="Stops waiting" />
      </p>

      {form.kind === 'text' && (
        <div className="field">
          <label htmlFor={`${id}-text`}>Your answer</label>
          <textarea id={`${id}-text`} rows={3} value={text} onChange={(e) => setText(e.target.value)} aria-describedby={faults.length ? faultsId : undefined} aria-invalid={faults.length ? true : undefined} />
        </div>
      )}
      {form.kind === 'number' && (
        <div className="field">
          <label htmlFor={`${id}-number`}>Your answer{form.integer ? ' (a whole number)' : ' (a number)'}</label>
          <input id={`${id}-number`} type="number" inputMode={form.integer ? 'numeric' : 'decimal'} step={form.integer ? 1 : 'any'} value={text} onChange={(e) => setText(e.target.value)} aria-describedby={faults.length ? faultsId : undefined} aria-invalid={faults.length ? true : undefined} />
        </div>
      )}
      {(form.kind === 'choice' || form.kind === 'boolean') && (
        <fieldset className="field" aria-describedby={faults.length ? faultsId : undefined}>
          <legend>Your answer</legend>
          {(form.kind === 'choice' ? form.options.map((o) => (typeof o === 'string' ? o : JSON.stringify(o))) : ['No', 'Yes']).map((label, i) => (
            <label key={label} className="choice">
              <input type="radio" name={`${id}-choice`} checked={choice === i} onChange={() => setChoice(i)} /> {label}
            </label>
          ))}
        </fieldset>
      )}
      {form.kind === 'json' && (
        <JsonEditor
          label="Your answer, as JSON"
          value={text}
          onChange={setText}
          rows={6}
          help={
            <>
              The answer must match the question's schema:
              <code className="schema-inline">{prettyJson(schema)}</code>
            </>
          }
        />
      )}

      {faults.length > 0 && (
        <div id={faultsId} className="field-error" role="alert">
          <p>The answer does not match what the question asks for:</p>
          <ul>
            {faults.map((f) => (
              <li key={f}>{f}</li>
            ))}
          </ul>
        </div>
      )}
      <ErrorMessage error={state.error} title="The answer was not taken" />
      <div className="button-row">
        <button type="submit" className="button button-primary" disabled={state.busy}>
          {state.busy ? 'Sending…' : 'Send the answer'}
        </button>
      </div>
    </form>
  );
}
