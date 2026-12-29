const byId = id => document.getElementById(id);
const signIn = byId('signin');
const request = byId('request');
const accountMenu = byId('mobileAccountMenu');
const menuToggle = byId('menuToggle');
const mobileLayout = matchMedia('(max-width: 767px)');
const ownDepartmentForm = byId('ownDepartmentForm');

const format = date => new Date(date + 'T12:00:00').toLocaleDateString('ru-RU');
const statuses = { Pending: 'На согласовании', Approved: 'Согласовано', Rejected: 'Отклонено', Cancelled: 'Отменено' };
const roles = { Employee: 'Сотрудник', Manager: 'Руководитель', HR: 'Администратор' };
const sessionKey = 'hr-system.session';
let token;
let user;
let timer;
let expiryTimer;

function placeAccountControls() {
  const controls = byId('accountControls');
  if (mobileLayout.matches) accountMenu.append(controls);
  else {
    accountMenu.close();
    byId('account').insertBefore(controls, accountMenu);
  }
}

placeAccountControls();
mobileLayout.addEventListener('change', placeAccountControls);
menuToggle.onclick = () => {
  accountMenu.showModal();
  menuToggle.setAttribute('aria-expanded', 'true');
};
byId('menuClose').onclick = () => accountMenu.close();
accountMenu.addEventListener('close', () => menuToggle.setAttribute('aria-expanded', 'false'));
accountMenu.addEventListener('click', event => {
  if (event.target.closest('#tabs button')) {
    accountMenu.close();
    window.scrollTo(0, 0);
  } else if (event.target.closest('#mobileLinks a')) {
    accountMenu.close();
  } else if (event.target === accountMenu) {
    const { left, right, top, bottom } = accountMenu.getBoundingClientRect();
    if (event.clientX < left || event.clientX >= right || event.clientY < top || event.clientY >= bottom)
      accountMenu.close();
  }
});

function element(tag, text, className = '') {
  const item = document.createElement(tag);
  item.textContent = text;
  item.className = className;
  return item;
}

async function api(port, path, body) {
  const url = new URL(path, location.origin);
  url.port = port;
  const session = token;
  const headers = session ? { Authorization: 'Bearer ' + session } : {};
  if (body) headers['Content-Type'] = 'application/json';
  const response = await fetch(url, {
    method: body ? 'POST' : 'GET', headers, body: JSON.stringify(body)
  }).catch(() => { throw new Error('Нет связи с сервисом. Повторите попытку.'); });
  const result = await response.json().catch(() => ({}));
  if (response.status === 401) {
    if (session && token === session) logout();
    const error = new Error(result.code === 'account_blocked'
      ? result.detail
      : 'Проверьте логин и пароль или войдите заново.');
    error.status = response.status;
    throw error;
  }
  if (!response.ok) {
    const error = new Error(result.detail || Object.values(result.errors || {}).flat()[0] || 'Операция недоступна.');
    error.status = response.status;
    error.code = result.code;
    throw error;
  }
  return result;
}

function saveSession(session) {
  try {
    if (session) sessionStorage.setItem(sessionKey, JSON.stringify(session));
    else sessionStorage.removeItem(sessionKey);
  } catch {
    // The current tab can still use its in-memory session if storage is disabled.
  }
}

function logout(forgetSession = true) {
  clearInterval(timer);
  clearTimeout(expiryTimer);
  if (forgetSession) saveSession(null);
  accountMenu.close();
  resetAdmin();
  token = user = null;
  byId('dashboard').hidden = byId('account').hidden = true;
  byId('login').hidden = false;
  signIn.reset();
  request.reset();
  ownDepartmentForm.reset();
  byId('ownDepartmentStatus').textContent = '';
  for (const id of ['list', 'messages', 'days', 'feedback', 'duration', 'name']) byId(id).replaceChildren();
}

function showError(error) {
  const target = byId('login').hidden ? byId('feedback') : signIn.querySelector('.error');
  target.className = 'error';
  target.textContent = error.message;
}

async function notifications() {
  const current = user;
  const messages = await api(5304, '/api/notifications');
  if (current !== user) return;
  const inbox = byId('messages');
  inbox.replaceChildren();
  if (!messages.length) inbox.append(element('small', 'Уведомлений пока нет'));
  for (const item of messages) {
    const row = element('div', '', 'record');
    row.append(element('span', item.message), element('small', new Date(item.decidedAt).toLocaleString('ru-RU')));
    inbox.append(row);
  }
}

async function refresh() {
  byId('feedback').textContent = '';
  const current = user;
  const employee = current.role === 'Employee';
  if (current.role === 'Manager') {
    if (section === 'departments') {
      await loadDepartmentDirectory(current);
      return;
    }
    drawAdmin();
  }
  const entries = await api(5303, '/api/leave/requests');
  const names = new Map();
  if (current.role === 'HR') {
    await loadAdmin(current, entries);
    return;
  }
  if (!employee) {
    await Promise.all([...new Set(entries.map(entry => entry.employeeId))].map(async id => {
      try {
        const person = await api(5302, '/api/employees/' + id);
        names.set(id, person.name);
      } catch (error) {
        if (error.status !== 403) throw error;
        names.set(id, 'Сотрудник №' + id);
      }
    }));
  }
  if (current !== user || (current.role === 'Manager' && section !== 'requests')) return;
  renderRequests(entries, names, current);
  if (employee) {
    const [balance, departmentOptions, profile] = await Promise.all([
      api(5303, '/api/leave/balance'),
      api(5302, '/api/departments/options'),
      api(5302, '/api/employees/' + current.id)
    ]);
    if (current !== user) return;
    byId('days').textContent = balance.remainingDays;
    const department = ownDepartmentForm.elements.department;
    department.replaceChildren(new Option('Выберите отдел', ''),
      ...departmentOptions.map(name => new Option(name, name)));
    department.value = profile.department || '';
    byId('saveOwnDepartment').disabled = !departmentOptions.length;
    byId('role').textContent = roles.Employee + (profile.department ? ' · ' + profile.department : '');
    await notifications();
  }
}

ownDepartmentForm.onsubmit = async event => {
  event.preventDefault();
  const button = byId('saveOwnDepartment');
  const status = byId('ownDepartmentStatus');
  button.disabled = true;
  status.textContent = '';
  try {
    const { name } = await api(5302, '/api/employees/me/department', {name: ownDepartmentForm.elements.department.value});
    byId('role').textContent = roles.Employee + ' · ' + name;
    status.className = 'small mt-2 mb-0 text-secondary';
    status.textContent = 'Отдел сохранён.';
  } catch (error) {
    if (user) {
      status.className = 'small mt-2 mb-0 error';
      status.textContent = error.message;
    } else showError(error);
  } finally {
    button.disabled = false;
  }
};

function renderRequests(entries, names, current) {
  const employee = current.role === 'Employee';
  const list = byId('list');
  list.replaceChildren();
  if (!entries.length) list.append(element('small', 'Заявок пока нет'));
  for (const entry of entries) {
    const row = element('div', '', 'record');
    const info = element('div', '');
    if (!employee) info.append(element('strong', names.get(entry.employeeId)));
    info.append(element('div', format(entry.start) + ' — ' + format(entry.end)), element('small', entry.days + ' дн.'));
    if (entry.decidedAt && ['Approved', 'Cancelled'].includes(entry.status)) {
      const date = new Date(entry.decidedAt).toLocaleString('ru-RU', { dateStyle: 'short', timeStyle: 'short' });
      const approver = entry.decidedByName || 'согласовавший не сохранён';
      info.append(element('small', 'Согласование: ' + approver + ' · ' + date, 'd-block'));
    }
    row.append(info, element('span', statuses[entry.status], 'status ' + ({Approved:'status-green',Cancelled:'status-secondary',Rejected:'status-red',Pending:'status-yellow'})[entry.status]));
    if (current.role === 'Manager' && entry.status === 'Pending') {
      const actions = element('div', '', 'actions');
      for (const approved of [true, false]) {
        const button = element('button', approved ? 'Согласовать' : 'Отклонить', approved ? 'btn btn-primary' : 'btn btn-outline-danger');
        button.onclick = async () => {
          for (const item of actions.children) item.disabled = true;
          try {
            await api(5303, '/api/leave/requests/' + entry.id + '/decision', { approved });
            await refresh();
          } catch (error) {
            if (error.status === 409) await refresh().catch(showError);
            showError(error);
          } finally {
            for (const item of actions.children) item.disabled = false;
          }
        };
        actions.append(button);
      }
      row.append(actions);
    }
    if (employee && ['Pending', 'Approved'].includes(entry.status)
        && entry.start > new Date().toISOString().slice(0, 10)) {
      const cancel = element('button', 'Отменить отпуск', 'btn btn-outline-secondary');
      cancel.onclick = async () => {
        cancel.disabled = true;
        try {
          await api(5303, '/api/leave/requests/' + entry.id + '/cancel', {});
          await refresh();
          byId('feedback').className = '';
          byId('feedback').textContent = 'Отпуск отменён.';
        } catch (error) {
          showError(error);
          cancel.disabled = false;
        }
      };
      row.append(cancel);
    }
    list.append(row);
  }
}

function sessionExpired() {
  logout();
  showError(new Error('Сеанс завершён. Войдите снова.'));
}

async function openDashboard(session) {
  token = session.token;
  user = await api(5301, '/api/auth/me');
  const profile = await api(5302, '/api/employees/' + user.id);
  const employee = user.role === 'Employee';
  byId('mobileLinks').hidden = !employee;
  byId('mobileLeave').hidden = byId('mobileInbox').hidden = !employee;
  byId('name').textContent = profile.name;
  byId('role').textContent = roles[user.role] + (user.role !== 'HR' && profile.department ? ' · ' + profile.department : '');
  byId('title').textContent = employee ? 'Мои отпуска' : user.role === 'Manager' ? 'Согласование отпусков' : 'Администрирование';
  byId('personal').hidden = byId('inbox').hidden = !employee;
  if (user.role === 'Manager') section = 'requests';
  await refresh();
  if (session.expiresAt <= Date.now()) {
    sessionExpired();
    return;
  }
  byId('login').hidden = true;
  byId('account').hidden = byId('dashboard').hidden = false;
  signIn.reset();
  expiryTimer = setTimeout(sessionExpired, session.expiresAt - Date.now());
  timer = setInterval(() => {
    if (employee) notifications().catch(showError);
    else api(5301, '/api/auth/me').catch(error => {
      if (error.status === 401) showError(error);
    });
  }, 10000);
}

async function restoreSession() {
  let session;
  try {
    session = JSON.parse(sessionStorage.getItem(sessionKey));
  } catch {
    byId('login').hidden = false;
    return;
  }
  if (typeof session?.token !== 'string' || !session.token || !Number.isFinite(session.expiresAt)) {
    byId('login').hidden = false;
    return;
  }
  if (session.expiresAt <= Date.now()) {
    sessionExpired();
    return;
  }
  const loading = byId('restoringSession');
  loading.classList.add('is-restoring');
  const earliestHide = performance.now() + 2000;
  try {
    await openDashboard(session);
  } catch (error) {
    logout(error.status === 401);
    showError(error);
  } finally {
    const remaining = earliestHide - performance.now();
    if (remaining > 0) await new Promise(resolve => setTimeout(resolve, remaining));
    loading.classList.remove('is-restoring');
  }
}

signIn.onsubmit = async event => {
  event.preventDefault();
  signIn.querySelector('.error').textContent = '';
  const button = signIn.querySelector('button');
  button.disabled = true;
  try {
    const { accessToken, expiresIn } = await api(5301, '/api/auth/login', Object.fromEntries(new FormData(signIn)));
    const session = { token: accessToken, expiresAt: Date.now() + expiresIn * 1000 };
    saveSession(session);
    await openDashboard(session);
  } catch (error) {
    logout();
    showError(error);
  } finally {
    button.disabled = false;
  }
};
document.addEventListener('DOMContentLoaded', restoreSession, {once:true});

request.elements.start.min = new Date().toISOString().slice(0,10);
request.oninput = () => {
  const {start, end} = request.elements;
  end.min = start.value || start.min;
  const days = (end.valueAsNumber - start.valueAsNumber) / 86400000 + 1;
  byId('duration').textContent = days > 0 ? 'Календарных дней — ' + days : '';
};
request.onsubmit = async event => {
  event.preventDefault();
  const button = request.querySelector('button');
  button.disabled = true;
  try {
    await api(5303, '/api/leave/requests', Object.fromEntries(new FormData(request)));
    request.reset();
    request.oninput();
    await refresh();
    byId('feedback').className = '';
    byId('feedback').textContent = 'Заявка отправлена руководителю.';
  } catch (error) {
    showError(error);
  } finally {
    button.disabled = false;
  }
};
byId('exit').onclick = () => logout();
byId('reload').onclick = () => refresh().catch(showError);
