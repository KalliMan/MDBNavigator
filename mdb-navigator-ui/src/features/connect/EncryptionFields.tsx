import { useId } from 'react';
import { HOST_NAME_IN_CERTIFICATE_MAX_LENGTH, EncryptionMode } from '../../models/connect/encryption';
import { sqlDialect } from '../../models/connect/sqlDialect';
import Checkbox from '../../ui/common/Checkbox';
import FormField from '../../ui/common/FormField';
import Select from '../../ui/common/Select';
import TextField from '../../ui/common/TextField';
import { ConnectForm, takesCertificateName } from './savedConnectionForm';

interface Props {
  form: ConnectForm;
  // The message for the certificate name.
  error?: string;
  disabled?: boolean;
  onChange: (changes: Partial<ConnectForm>) => void;
}

// The connect dialog's rows for how the connection is encrypted, in the words of the server type's own tools (the
// dialect's label and options). Rows of the dialog's two-column grid: the parent must be that grid.
export default function EncryptionFields({ form, error, disabled, onChange }: Props) {
  const baseId = useId();
  const selectId = `${baseId}-encryption`;
  const hintId = `${selectId}-hint`;
  const { label, options } = sqlDialect(form.serverType).encryption;
  const chosen = options.find(o => o.value === form.encryption);
  // Only SQL Server's Mandatory has a box: PostgreSQL's modes say whether the certificate is checked.
  const hasTrustBox = options.some(o => o.value === 'mandatory');

  return (
    <>
      <FormField layout="side" label={label} htmlFor={selectId} hint={chosen?.hint} messageId={hintId}>
        <Select
          id={selectId}
          values={options.map(o => ({ value: o.value, text: o.text }))}
          value={form.encryption}
          disabled={disabled}
          describedBy={chosen ? hintId : undefined}
          onChange={value => onChange({ encryption: value as EncryptionMode })}
        />
      </FormField>

      {hasTrustBox && (
        <div className="col-start-2">
          {/* Strict always checks: the box is shown unticked and can't be ticked. */}
          <Checkbox
            checked={form.encryption === 'mandatory' && form.trustServerCertificate}
            disabled={disabled || form.encryption !== 'mandatory'}
            onChange={checked => onChange({ trustServerCertificate: checked })}
          >
            Trust server certificate
          </Checkbox>
        </div>
      )}

      {takesCertificateName(form) && (
        // SSMS's "Host name in certificate": too long for the label column, so the label is shorter and the hint says it.
        <TextField
          layout="side"
          label="Certificate name"
          type="text"
          placeholder="Optional: the host above"
          hint="Host name in certificate, when it isn't the host above."
          maxLength={HOST_NAME_IN_CERTIFICATE_MAX_LENGTH}
          autoComplete="off"
          error={error}
          value={form.hostNameInCertificate}
          onChange={value => onChange({ hostNameInCertificate: value })}
        />
      )}
    </>
  );
}
