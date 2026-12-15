import { useEffect, useRef, useState } from "react";
import { Link } from "react-router";
import useAuth from "../../contexts/auth/useAuth";
import authApi from "../../services/authApi";
import Notice from "../../ui/common/Notice";
import FormField from "../../ui/common/FormField";
import { AuthField, SubmitButton } from "../auth/AuthControls";
import AuthLayout from "../auth/AuthLayout";
import Captcha from "../captcha/Captcha";
import useCaptchaEnabled from "../captcha/useCaptchaEnabled";
import { DEMO_CONTACT_MESSAGE_MAX_LENGTH } from "./demoContactLimits";
import { DemoErrors, toDemoErrors } from "./demoErrors";

// /contact (the demo is on): a visitor writes to the demo's owner without an email program and without seeing the
// owner's address. The server sends the message as an email and stores nothing. Its link is on the start page and in a
// guest's top bar, where it opens a new tab: leaving the workspace would lose the guest's work.
export default function DemoContactPage() {
  const { user } = useAuth();
  // A guest's name is known; their email isn't (a guest account's address is made up).
  const guestName = user?.guest?.name ?? '';
  const [name, setName] = useState(guestName);
  const [email, setEmail] = useState('');
  const [message, setMessage] = useState('');
  const [errors, setErrors] = useState<DemoErrors>({});
  const [busy, setBusy] = useState(false);
  const [sent, setSent] = useState(false);
  const captchaEnabled = useCaptchaEnabled();
  const [captchaToken, setCaptchaToken] = useState<string | null>(null);
  // A token works once: a new key remounts the widget for a fresh one after every attempt.
  const [captchaKey, setCaptchaKey] = useState(0);
  const messageId = 'contact-message';
  const messageNoteId = `${messageId}-note`;
  const thanksRef = useRef<HTMLDivElement>(null);

  // The form is gone once the message is sent: the focus would be lost with it.
  useEffect(() => {
    if (sent) {
      thanksRef.current?.focus();
    }
  }, [sent]);

  async function submit(e: React.FormEvent) {
    e.preventDefault();
    // Checked before sending, so obvious mistakes don't cost a request (or a CAPTCHA). The server checks again.
    const found: DemoErrors = {};
    if (!name.trim()) {
      found.name = 'Please enter your name.';
    }
    if (!/^\S+@\S+\.\S+$/.test(email.trim())) {
      found.email = 'Please enter a valid email address.';
    }
    if (!message.trim()) {
      found.message = `Please write a message (at most ${DEMO_CONTACT_MESSAGE_MAX_LENGTH} characters).`;
    }
    if (captchaEnabled && !captchaToken) {
      found.form ??= 'Please complete the CAPTCHA.';
    }
    setErrors(found);
    if (Object.keys(found).length > 0) {
      return;
    }

    setBusy(true);
    try {
      await authApi.demoContact(name.trim(), email.trim(), message.trim(), captchaToken);
      setSent(true);
    } catch (error) {
      // Everything typed stays; only the CAPTCHA starts again.
      setErrors(toDemoErrors(error));
      setBusy(false);
      setCaptchaToken(null);
      setCaptchaKey(k => k + 1);
    }
  }

  if (sent) {
    return (
      <AuthLayout title="Contact me">
        <div ref={thanksRef} tabIndex={-1} role="status" className="grid gap-4 outline-none">
          <p className="text-sm text-fg">Thank you, your message was sent.</p>
          {/* A guest's tab was opened from the workspace: they close it instead. */}
          {!user?.guest && (
            <Link to="/" className="text-center text-sm font-medium text-accent-strong hover:underline">Back to the start page</Link>
          )}
        </div>
      </AuthLayout>
    );
  }

  return (
    <AuthLayout title="Contact me">
      <p className="text-sm text-fg">Questions, feedback or a job to talk about? Write to me here.</p>
      <form className="grid gap-4" onSubmit={e => void submit(e)} noValidate>
        {errors.form && <Notice tone="error">{errors.form}</Notice>}
        <AuthField label="Name" type="text" autoComplete="name" autoFocus={!guestName} value={name} error={errors.name} onChange={setName} />
        <AuthField label="Email" type="email" autoComplete="email" autoFocus={!!guestName} value={email} error={errors.email}
          hint="So I can answer you." onChange={setEmail} />
        <FormField label="Message" htmlFor={messageId} layout="stacked" size="lg" error={errors.message} messageId={messageNoteId}>
          <textarea
            id={messageId}
            value={message}
            rows={6}
            maxLength={DEMO_CONTACT_MESSAGE_MAX_LENGTH}
            spellCheck
            aria-invalid={errors.message ? true : undefined}
            aria-describedby={errors.message ? messageNoteId : undefined}
            onChange={e => setMessage(e.target.value)}
            className={`block max-h-[50vh] min-h-24 w-full resize-y rounded-[3px] border bg-canvas px-3 py-2 text-fg outline-none placeholder:text-fg-faint focus:border-accent focus:ring-2 focus:ring-accent/30 ${errors.message ? 'border-danger' : 'border-line'}`}
          />
        </FormField>
        <Captcha key={captchaKey} onToken={setCaptchaToken} />
        <SubmitButton busy={busy}>Send message</SubmitButton>
        <p className="text-center text-xs text-fg-muted">Your message is sent by email. This app doesn&apos;t store it.</p>
      </form>
    </AuthLayout>
  );
}
