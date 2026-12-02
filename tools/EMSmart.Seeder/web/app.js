const scenarioSelect = document.getElementById('scenario');
const scenarioDescription = document.getElementById('scenarioDescription');
const parameterFields = document.getElementById('parameterFields');
const connectionStringInput = document.getElementById('connectionString');
const targetPreview = document.getElementById('targetPreview');
const toggleConnectionString = document.getElementById('toggleConnectionString');
const modeSelect = document.getElementById('mode');
const runButton = document.getElementById('runButton');
const result = document.getElementById('result');
const resultHeading = document.getElementById('resultHeading');
const resultMessage = document.getElementById('resultMessage');
const resultDetails = document.getElementById('resultDetails');
const resultJson = document.getElementById('resultJson');
const liveTimer = document.getElementById('liveTimer');
const migrationTimer = document.getElementById('migrationTimer');
const scenarioTimer = document.getElementById('scenarioTimer');
const totalTimer = document.getElementById('totalTimer');
const csrfToken = document.querySelector('meta[name="csrf-token"]').content;
let scenarios = [];

async function loadScenarios() {
  const response = await fetch('/api/scenarios');
  scenarios = await response.json();
  scenarioSelect.innerHTML = scenarios
    .map(scenario => `<option value="${escapeHtml(scenario.name)}">${escapeHtml(scenario.name)}</option>`)
    .join('');
  updateScenario();
}

function selectedScenario() {
  return scenarios.find(scenario => scenario.name === scenarioSelect.value);
}

function updateScenario() {
  const scenario = selectedScenario();
  scenarioDescription.textContent = scenario?.description ?? '';
  renderModes(scenario?.supportedModes ?? []);
  renderParameters(scenario?.parameters ?? []);
}

function renderModes(supportedModes) {
  modeSelect.innerHTML = supportedModes
    .map(mode => `<option value="${escapeHtml(mode)}">${escapeHtml(formatMode(mode))}</option>`)
    .join('');
}

function formatMode(mode) {
  return mode === 'ResetScenario' ? 'Reset scenario' : mode;
}

function renderParameters(parameters) {
  if (parameters.length === 0) {
    parameterFields.innerHTML = '<p class="hint">This scenario has no configurable parameters.</p>';
    return;
  }

  parameterFields.innerHTML = '<h3>Declared parameters</h3>' + parameters.map(parameter => {
    const name = escapeHtml(parameter.name);
    const type = escapeHtml(parameter.type);
    const required = parameter.required ? ' *' : '';
    const description = escapeHtml(parameter.description);

    if (parameter.type === 'bool') {
      const checked = parameter.defaultValue === true || String(parameter.defaultValue).toLowerCase() === 'true';
      return `<label class="boolean-parameter">
        <span class="boolean-control">
          <input data-parameter-name="${name}"
                 data-parameter-type="${type}"
                 type="checkbox"
                 ${checked ? 'checked' : ''} />
          <span>${name}${required}</span>
        </span>
        <span class="hint">${description}</span>
      </label>`;
    }

    const defaultValue = parameter.defaultValue ?? '';
    const inputType = parameter.type === 'int' ? 'number' : 'text';
    return `<label>${name}${required}
      <input data-parameter-name="${name}"
             data-parameter-type="${type}"
             type="${inputType}"
             value="${escapeHtml(String(defaultValue))}" />
      <span class="hint">${description}</span>
    </label>`;
  }).join('');
}

function collectParameters() {
  const parameters = {};
  for (const input of parameterFields.querySelectorAll('input[data-parameter-name]')) {
    const type = input.dataset.parameterType;
    if (type === 'bool') {
      parameters[input.dataset.parameterName] = input.checked;
      continue;
    }
    if (input.value === '') continue;
    parameters[input.dataset.parameterName] = type === 'int' ? Number(input.value) : input.value;
  }
  return parameters;
}

function updateTargetPreview() {
  const value = connectionStringInput.value;
  const host = readConnectionPart(value, 'Host') ?? '?';
  const database = readConnectionPart(value, 'Database') ?? '?';
  const username = readConnectionPart(value, 'Username') ?? readConnectionPart(value, 'User ID') ?? '?';
  targetPreview.textContent = `Target: Host=${host}, Database=${database}, Username=${username}.`;
}

function readConnectionPart(connectionString, key) {
  const prefix = `${key.toLowerCase()}=`;
  const part = connectionString.split(';').find(value => value.trim().toLowerCase().startsWith(prefix));
  return part ? part.substring(part.indexOf('=') + 1).trim() : null;
}

function formatMilliseconds(value) {
  return Number.isFinite(value) ? `${(value / 1000).toFixed(3)} s` : '—';
}

function setResult(state, heading, message, details = null) {
  result.className = `result-status result-status--${state}`;
  resultHeading.textContent = heading;
  resultMessage.textContent = message;
  resultDetails.hidden = details === null;
  resultJson.textContent = details === null ? '' : JSON.stringify(details, null, 2);
}

function escapeHtml(value) {
  return String(value)
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#039;');
}

scenarioSelect.addEventListener('change', updateScenario);
connectionStringInput.addEventListener('input', updateTargetPreview);
toggleConnectionString.addEventListener('click', () => {
  const isVisible = connectionStringInput.type === 'text';
  connectionStringInput.type = isVisible ? 'password' : 'text';
  toggleConnectionString.textContent = isVisible ? 'Show' : 'Hide';
  toggleConnectionString.setAttribute('aria-pressed', String(!isVisible));
});

runButton.addEventListener('click', async () => {
  if (!connectionStringInput.value.trim()) {
    setResult('error', 'Connection string required.', 'Paste the marked local database connection string before running.');
    connectionStringInput.focus();
    return;
  }

  const mode = document.getElementById('mode').value;
  const confirmReset = mode !== 'ResetScenario' || window.confirm(
    'Reset this scenario? Only scenario-owned data should be deleted, but this action is destructive.');
  if (!confirmReset) {
    setResult('idle', 'Run cancelled.', 'No database changes were requested.');
    return;
  }

  migrationTimer.textContent = 'Running…';
  scenarioTimer.textContent = 'Waiting…';
  totalTimer.textContent = 'Running…';
  setResult('running', 'Seeder is running…', 'Applying migrations, then seeding the selected scenario.');
  runButton.disabled = true;
  const startedAt = performance.now();
  const interval = window.setInterval(() => {
    liveTimer.textContent = `${((performance.now() - startedAt) / 1000).toFixed(3)} s`;
  }, 50);

  try {
    const response = await fetch('/api/run', {
      method: 'POST',
      headers: {
        'Content-Type': 'application/json',
        'X-EMSmart-CSRF-Token': csrfToken
      },
      body: JSON.stringify({
        scenario: scenarioSelect.value,
        connectionString: connectionStringInput.value,
        fakerSeed: Number(document.getElementById('fakerSeed').value || 12345),
        tenant: document.getElementById('tenant').value || 'EMS|MC',
        mode,
        parameters: collectParameters(),
        confirmReset
      })
    });
    const body = await response.json();
    if (!response.ok) throw new Error(body.error ?? `HTTP ${response.status}`);

    migrationTimer.textContent = formatMilliseconds(body.migrationDurationMs);
    scenarioTimer.textContent = formatMilliseconds(body.scenarioDurationMs);
    totalTimer.textContent = formatMilliseconds(body.totalDurationMs);
    const state = body.succeeded ? 'success' : 'error';
    const heading = body.succeeded ? 'Seed completed successfully.' : 'Seed completed with errors.';
    const message = `${body.scenario} (${formatMode(body.mode)}) finished against ${body.targetDatabase}. Report: ${body.reportPath}`;
    setResult(state, heading, message, body);
  } catch (error) {
    migrationTimer.textContent = 'Failed';
    scenarioTimer.textContent = 'Failed';
    totalTimer.textContent = `${((performance.now() - startedAt) / 1000).toFixed(3)} s`;
    setResult('error', 'Seed run failed.', error.message, { error: error.message });
  } finally {
    window.clearInterval(interval);
    liveTimer.textContent = `${((performance.now() - startedAt) / 1000).toFixed(3)} s`;
    runButton.disabled = false;
  }
});

updateTargetPreview();
loadScenarios().catch(error => setResult(
  'error',
  'Failed to load scenarios.',
  error.message,
  { error: error.message }));
