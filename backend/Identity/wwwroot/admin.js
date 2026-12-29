const editor = byId('editor');
const form = byId('editForm');
const fields = form.elements;
const departmentEditor = byId('departmentEditor');
const departmentForm = byId('departmentForm');
const departmentRemoval = byId('departmentRemoval');
let staff = [];
let requests = [];
let departments = [];
let section = 'people';
let selected;
let departmentToRemove;
const baseAdminId = 3;
const creationDateFormat = new Intl.DateTimeFormat('ru-RU', {dateStyle:'short', timeStyle:'medium'});
const compareDepartments = (first, second) => first.name.localeCompare(second.name, 'ru');

function creationDetails(person) {
  const creator = person.createdByLogin || (person.createdAt ? 'Система' : 'не указан');
  const date = person.createdAt ? creationDateFormat.format(new Date(person.createdAt)) : 'не указаны';
  return [
    element('div', 'Создатель: ' + creator),
    element('div', 'Дата и время создания: ' + date)
  ];
}

function resetAdmin() {
  staff = [];
  requests = [];
  departments = [];
  selected = null;
  section = 'people';
  editor.close();
  departmentEditor.close();
  departmentRemoval.close();
  departmentToRemove = null;
  form.reset();
  byId('people').replaceChildren();
  byId('departmentList').replaceChildren();
  byId('departments').hidden = true;
  byId('tabs').hidden = byId('tools').hidden = byId('people').hidden = true;
  byId('requests').hidden = false;
  byId('add').hidden = true;
  byId('listTitle').hidden = false;
  byId('search').value = '';
  byId('filter').replaceChildren();
}

async function loadAdmin(current, entries) {
  const [accounts, profiles, balances, departmentRecords] = await Promise.all([
    api(5301, '/api/admin/accounts'), api(5302, '/api/employees/'), api(5303, '/api/admin/balances/'),
    api(5302, '/api/departments/')
  ]);
  if (current !== user) return;
  const people = new Map(profiles.map(profile => [profile.id, profile]));
  const days = new Map(balances.map(balance => [balance.employeeId, balance]));
  staff = accounts.map(account => ({
    ...account, ...people.get(account.id), balance: days.get(account.id)
  }));
  requests = entries;
  departments = departmentRecords.sort(compareDepartments);
  byId('tabs').hidden = false;
  if (!byId('filter').options.length) switchSection('people');
  else drawAdmin();
}

function switchSection(value) {
  section = value;
  if (user.role === 'Manager') {
    refresh().catch(showError);
    return;
  }
  const options = section === 'people'
    ? {all:'Все записи', active:'Доступ открыт', blocked:'Доступ закрыт', HR:'Администраторы', Manager:'Руководители', Employee:'Сотрудники'}
    : {all:'Все статусы', ...statuses};
  byId('filter').replaceChildren(...Object.entries(options).map(([key, label]) => new Option(label, key)));
  byId('search').value = '';
  drawAdmin();
}

function drawAdmin() {
  const directory = section === 'people';
  const departmentDirectory = section === 'departments';
  const hr = user.role === 'HR';
  byId('title').textContent = {people:'Сотрудники', departments:'Отделы',
    requests:hr ? 'Заявки на отпуск' : 'Согласование отпусков'}[section];
  byId('listTitle').hidden = hr;
  byId('tabs').hidden = false;
  byId('peopleTab').hidden = !hr;
  byId('peopleTab').classList.toggle('active', directory);
  byId('departmentsTab').classList.toggle('active', departmentDirectory);
  byId('requestsTab').classList.toggle('active', section === 'requests');
  byId('people').hidden = !directory;
  byId('requests').hidden = section !== 'requests';
  byId('departments').hidden = !departmentDirectory;
  byId('tools').hidden = departmentDirectory || !hr;
  byId('add').hidden = section === 'requests';
  byId('addLabel').textContent = departmentDirectory ? 'Добавить отдел' : 'Добавить сотрудника';
  if (departmentDirectory) {
    byId('departmentList').replaceChildren(...departments.map(department => {
      const item = element('li', '', 'list-group-item department-row');
      const details = element('div', '', 'department-creation small text-secondary');
      if (department.createdAt || department.createdByLogin) details.append(...creationDetails(department));
      else details.textContent = 'Нет данных о создании';
      const remove = element('button', 'Удалить', 'btn btn-outline-danger btn-sm');
      remove.type = 'button';
      remove.setAttribute('aria-label', 'Удалить отдел ' + department.name);
      remove.onclick = () => {
        departmentToRemove = department.name;
        byId('departmentRemovalName').textContent = department.name;
        byId('departmentRemovalError').hidden = true;
        departmentRemoval.showModal();
      };
      item.append(element('span', department.name), details, remove);
      return item;
    }));
    byId('emptyDepartments').hidden = departments.length > 0;
    return;
  }
  if (!hr) return;
  const filter = byId('filter').value;
  const query = byId('search').value.trim().toLowerCase();
  const matches = staff.filter(person => [person.name, person.department, person.login]
    .some(value => value?.toLowerCase().includes(query)));
  if (!directory) {
    const names = new Map(matches.map(person => [person.id, person.name || person.login]));
    const rows = requests.filter(item => names.has(item.employeeId) && (filter === 'all' || filter === item.status));
    renderRequests(rows, names, user);
    return;
  }

  const table = element('table', '', 'table table-vcenter table-hover card-table');
  table.setAttribute('role', 'table');
  const header = table.createTHead().insertRow();
  const columns = ['Сотрудник', 'Отдел', 'Роль', 'Дни', 'Доступ', ''];
  for (const label of columns) {
    const cell = element('th', label);
    cell.scope = 'col';
    header.append(cell);
  }
  const body = table.createTBody();
  body.setAttribute('role', 'rowgroup');
  for (const person of matches) {
    if (![person.role, person.blocked ? 'blocked' : 'active', 'all'].includes(filter)) continue;
    const row = body.insertRow();
    const name = row.insertCell();
    const identity = element('div', '', 'd-flex align-items-center gap-3');
    const initials = (person.name || person.login).split(/ +/).slice(0,2).map(word => word[0]).join('').toUpperCase();
    const colors = ['azure','indigo','teal','orange'];
    const avatar = element('span', initials, 'avatar bg-' + colors[person.id % colors.length] + '-lt');
    const description = element('div', '');
    description.append(element('strong', person.name || 'Карточка не заполнена'), element('small', person.login, 'd-block text-secondary'));
    const creation = element('div', '', 'small text-secondary');
    if (person.createdAt || person.createdByLogin) creation.append(...creationDetails(person));
    else creation.textContent = 'Нет данных о создании';
    description.append(creation);
    identity.append(avatar, description);
    name.append(identity);
    row.insertCell().textContent = person.department || '—';
    row.insertCell().textContent = roles[person.role];
    row.insertCell().textContent = person.balance?.remainingDays ?? '—';
    row.insertCell().append(element('span', person.blocked ? 'Закрыт' : 'Открыт', person.blocked ? 'status status-red' : 'status status-green'));
    const button = element('button', 'Изменить', 'btn btn-sm');
    button.prepend(element('i', '', 'ti pencil me-1'));
    button.onclick = () => openEditor(person);
    row.insertCell().append(button);
    row.setAttribute('role', 'row');
    for (const [index, cell] of Array.from(row.cells).entries()) {
      cell.setAttribute('role', 'cell');
      cell.dataset.label = columns[index];
    }
  }
  byId('people').replaceChildren(body.rows.length ? table : element('p', 'Ничего не найдено'));
}

async function loadDepartmentDirectory(current) {
  const records = await api(5302, '/api/departments/');
  if (current !== user || section !== 'departments') return;
  departments = records.sort(compareDepartments);
  drawAdmin();
}

function updateRole() {
  byId('conditions').disabled = byId('conditions').hidden = fields.role.value !== 'Employee';
}

function openEditor(person) {
  const protectedAccount = person?.id === baseAdminId || person?.id === user.id;
  selected = person;
  form.reset();
  byId('editError').textContent = '';
  byId('editTitle').textContent = person ? 'Учётная запись' : 'Новый сотрудник';
  const creation = byId('accountCreation');
  creation.hidden = !person;
  creation.replaceChildren(...(person ? creationDetails(person) : []));
  fields.login.value = person?.login || '';
  fields.login.disabled = protectedAccount;
  fields.role.value = person?.role || 'Employee';
  fields.role.disabled = protectedAccount;
  fields.fullName.value = person?.name || '';
  const currentDepartment = person?.department || '';
  const departmentOptions = departments.map(department => department.name);
  if (currentDepartment && !departmentOptions.includes(currentDepartment))
    departmentOptions.push(currentDepartment);
  fields.department.replaceChildren(new Option('Выберите отдел', ''),
    ...departmentOptions.map(name => new Option(name, name)));
  fields.department.value = currentDepartment;
  fields.days.value = person?.balance?.remainingDays ?? 28;
  fields.password.required = !person;
  byId('passwordLabel').hidden = fields.password.disabled = protectedAccount;
  byId('passwordLabel').querySelector('span').textContent = person ? 'Новый пароль (при смене)' : 'Пароль · минимум 8 символов';
  const managers = staff.filter(item => item.id !== person?.id && item.role === 'Manager'
    && item.name && (!item.blocked || person?.managerId === item.id));
  fields.manager.replaceChildren(new Option('Не назначен', ''), ...managers.map(item => new Option(item.name, item.id)));
  fields.manager.value = person?.managerId || '';
  byId('removeAccount').hidden = !person || protectedAccount;
  byId('removeAccount').textContent = 'Удалить учётную запись';
  byId('block').hidden = !person || protectedAccount || !person.name || (person.role === 'Employee' && !person.balance);
  byId('block').textContent = person?.blocked ? 'Открыть доступ' : 'Закрыть доступ';
  updateRole();
  editor.showModal();
}

async function submitEdit(operation) {
  byId('save').disabled = byId('block').disabled = byId('close').disabled = true;
  byId('editError').textContent = '';
  try {
    await operation();
    editor.close();
    form.reset();
    await refresh();
    byId('feedback').className = '';
    byId('feedback').textContent = 'Изменения сохранены.';
  } catch (error) {
    if (editor.open) {
      if (error.code === 'duplicate_login') {
        byId('editError').textContent = error.message;
        fields.login.focus();
        return;
      }
      byId('editError').textContent = error.message + ' Обновите список перед повторным редактированием.';
      await refresh().then(() => {
        const saved = staff.find(person => person.id === selected?.id);
        if (saved) selected = { ...saved, pendingActivation: selected.pendingActivation };
      }).catch(showError);
    } else showError(error);
  } finally {
    byId('save').disabled = byId('block').disabled = byId('close').disabled = false;
  }
}

form.onsubmit = event => {
  event.preventDefault();
  submitEdit(async () => {
    const login = fields.login.value.trim().toLowerCase();
    const password = fields.password.value;
    const role = fields.role.value;
    const name = fields.fullName.value.trim();
    const department = fields.department.value.trim();
    if (!name || !department) throw new Error('Укажите имя и отдел.');
    if (staff.some(item => item.id !== selected?.id && item.login === login))
      throw Object.assign(new Error('Ошибка! Данный пользователь уже существует'), {code:'duplicate_login'});
    if (!fields.login.disabled && !/^[a-z0-9._-]{3,40}$/.test(login))
      throw new Error('Логин должен содержать от 3 до 40 символов. Допустимы латинские буквы, цифры, точка, дефис и подчёркивание.');
    if (!selected) {
      const account = await api(5301, '/api/admin/accounts/', {login, password, role});
      selected = { ...account, pendingActivation: true };
      fields.login.disabled = fields.role.disabled = fields.password.disabled = true;
    }
    const id = selected.id;
    const managerId = role === 'Employee' && fields.manager.value ? Number(fields.manager.value) : null;
    const days = Number(fields.days.value);
    const saveProfile = async () => {
      if (name !== selected.name || department !== selected.department || managerId !== selected.managerId)
        await api(5302, '/api/employees/' + id, {name, department, managerId});
    };
    const saveBalance = async () => {
      if (role === 'Employee' && days !== selected.balance?.remainingDays)
        await api(5303, '/api/admin/balances/' + id, {days, version: selected.balance?.version});
    };
    const newRole = role !== selected.role ? role : undefined;
    const saveAccess = async () => {
      if (password || login !== selected.login || newRole)
        await api(5301, '/api/admin/accounts/' + id, {login, password:password || null, role:newRole});
    };

    if (newRole === 'Employee' && managerId !== null) {
      await saveBalance();
      await saveAccess();
      await saveProfile();
    } else {
      await saveProfile();
      await saveBalance();
      if (!selected.pendingActivation) await saveAccess();
    }
    if (selected.pendingActivation) await api(5301, '/api/admin/accounts/' + id, {blocked:false});
  });
};
byId('removeAccount').onclick = event => {
  const button = event.currentTarget;
  if (byId('save').disabled) return;
  if (button.textContent === 'Удалить учётную запись') {
    button.textContent = 'Подтвердить удаление ' + selected.login;
    return;
  }
  submitEdit(() => api(5301, '/api/admin/accounts/' + selected.id + '/delete', {}));
};
byId('block').onclick = () => submitEdit(() =>
  api(5301, '/api/admin/accounts/' + selected.id, {blocked:!selected.blocked}));
editor.oncancel = event => { if (byId('save').disabled) event.preventDefault(); };
byId('close').onclick = () => editor.close();
fields.role.onchange = updateRole;
byId('add').onclick = () => {
  if (section !== 'departments') {
    openEditor(null);
    return;
  }
  departmentForm.reset();
  byId('departmentError').hidden = true;
  departmentEditor.showModal();
};
departmentForm.onsubmit = async event => {
  event.preventDefault();
  const save = byId('saveDepartment');
  const error = byId('departmentError');
  save.disabled = byId('closeDepartment').disabled = true;
  error.hidden = true;
  try {
    const department = await api(5302, '/api/departments/', {name: departmentForm.elements.name.value.trim()});
    departments.push(department);
    departments.sort(compareDepartments);
    departmentEditor.close();
    drawAdmin();
  } catch (failure) {
    if (departmentEditor.open) {
      error.textContent = failure.message;
      error.hidden = false;
    } else showError(failure);
  } finally {
    save.disabled = byId('closeDepartment').disabled = false;
  }
};
byId('closeDepartment').onclick = () => departmentEditor.close();
departmentEditor.oncancel = event => { if (byId('saveDepartment').disabled) event.preventDefault(); };
byId('cancelDepartmentRemoval').onclick = () => departmentRemoval.close();
departmentRemoval.oncancel = event => {
  if (byId('confirmDepartmentRemoval').disabled) event.preventDefault();
};
byId('departmentRemovalForm').onsubmit = async event => {
  event.preventDefault();
  const confirm = byId('confirmDepartmentRemoval');
  const cancel = byId('cancelDepartmentRemoval');
  const error = byId('departmentRemovalError');
  confirm.disabled = cancel.disabled = true;
  error.hidden = true;
  try {
    await api(5302, '/api/departments/delete', {name: departmentToRemove});
    departmentRemoval.close();
    await refresh();
  } catch (failure) {
    if (departmentRemoval.open) {
      error.textContent = failure.message;
      error.hidden = false;
    } else showError(failure);
  } finally {
    confirm.disabled = cancel.disabled = false;
  }
};
byId('peopleTab').onclick = () => switchSection('people');
byId('departmentsTab').onclick = () => switchSection('departments');
byId('requestsTab').onclick = () => switchSection('requests');
byId('filter').onchange = byId('search').oninput = drawAdmin;
