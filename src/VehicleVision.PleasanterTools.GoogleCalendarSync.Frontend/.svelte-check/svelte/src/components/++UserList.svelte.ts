///<reference types="svelte" />
;
import { api } from '../lib/api';
import { errorText } from '../lib/errors';
import { ROLE_LABELS } from '../lib/i18n/labels';
import { dt, t } from '../lib/i18n/state.svelte';
import type { AdminUser, Me, Role } from '../lib/types';
import Modal from './Modal.svelte';
import Notice from './Notice.svelte';

;type $$ComponentProps =  { me: Me };function $$render() {

  
  
  
  
  
  
  

  let { me }:/*Ωignore_startΩ*/$$ComponentProps/*Ωignore_endΩ*/ = $props();

  let users = $state<AdminUser[]>([]);
  let loaded = $state(false);
  let error = $state('');
  let message = $state('');
  let adding = $state(false);
  let loginId = $state('');
  let password = $state('');
  let role = $state<Role>('Viewer');
  let busy = $state(false);

  async function load(): Promise<void> {
    const result = await api.users();
    loaded = true;
    if (!result.ok) {
      error = errorText(result);
      return;
    }

    users = result.value;
  }

  async function create(event: SubmitEvent): Promise<void> {
    event.preventDefault();
    busy = true;
    error = '';
    const result = await api.createUser(loginId.trim(), password, role);
    busy = false;
    password = '';
    if (!result.ok) {
      error = errorText(result);
      return;
    }

    adding = false;
    loginId = '';
    message = t('userCreated');
    await load();
  }

  async function changeRole(user: AdminUser, next: Role): Promise<void> {
    error = '';
    const result = await api.setUserRole(user.id, next);
    if (!result.ok) {
      error = errorText(result);
    }

    await load();
  }

  async function toggle(user: AdminUser): Promise<void> {
    error = '';
    const result = await api.setUserDisabled(user.id, !user.isDisabled);
    if (!result.ok) {
      error = errorText(result);
    }

    await load();
  }

  $effect(() => {
    void load();
  });
;
async () => {

 { svelteHTML.createElement("div", { "class":`page-head`,});
   { svelteHTML.createElement("h1", {});t('usersTitle'); }
   { svelteHTML.createElement("button", {     "type":`button`,"class":`btn primary`,"onclick":() => (adding = true),}); { svelteHTML.createElement("span", {   "class":`material-icons`,"aria-hidden":`true`,});  }t('userNew'); }
 }
if(message){ { const $$_ecitoN0C = __sveltets_2_ensureComponent(Notice); new $$_ecitoN0C({ target: __sveltets_2_any(), props: { children:() => { return __sveltets_2_any(0); },"kind":`ok`,}});message; Notice}}
if(error){ { const $$_ecitoN0C = __sveltets_2_ensureComponent(Notice); new $$_ecitoN0C({ target: __sveltets_2_any(), props: {children:() => { return __sveltets_2_any(0); },}});error; Notice}}

 { svelteHTML.createElement("div", { "class":`card table-wrap`,});
  if(!loaded){
     { svelteHTML.createElement("p", { "class":`muted`,});t('loading'); }
  }else{
     { svelteHTML.createElement("table", {});
       { svelteHTML.createElement("thead", {});
         { svelteHTML.createElement("tr", {});
           { svelteHTML.createElement("th", {});t('colLoginId'); }
           { svelteHTML.createElement("th", {});t('colRole'); }
           { svelteHTML.createElement("th", {});t('colStatus'); }
           { svelteHTML.createElement("th", {});t('colLastLogin'); }
           { svelteHTML.createElement("th", {});t('colCreated'); }
           { svelteHTML.createElement("th", {});t('colActions'); }
         }
       }
       { svelteHTML.createElement("tbody", {});
           for(let user of __sveltets_2_ensureArray(users)){user.id;
           { svelteHTML.createElement("tr", {});
             { svelteHTML.createElement("td", { "class":`mono`,});user.loginId; }
             { svelteHTML.createElement("td", {});
               { svelteHTML.createElement("select", {         "aria-label":t('fRole'),"value":user.role,"disabled":user.id === me.id,"onchange":(e) => changeRole(user, e.currentTarget.value as Role),});
                   for(let [value, key] of __sveltets_2_ensureArray(Object.entries(ROLE_LABELS))){value; { svelteHTML.createElement("option", {value,});t(key); }}
               }
             }
             { svelteHTML.createElement("td", {}); { svelteHTML.createElement("span", { "class":`badge ${user.isDisabled ? 'bad' : 'ok'}`,});user.isDisabled ? t('userDisabledBadge') : t('statusEnabled'); } }
             { svelteHTML.createElement("td", {});dt(user.lastLoginAt); }
             { svelteHTML.createElement("td", {});dt(user.createdAt); }
             { svelteHTML.createElement("td", { "class":`actions`,});
               { svelteHTML.createElement("button", {       "type":`button`,"class":`btn small`,"disabled":user.id === me.id,"onclick":() => toggle(user),});
                user.isDisabled ? t('userEnable') : t('userDisable');
               }
             }
           }
        }
       }
     }
  }
 }

if(adding){
   { const $$_ladoM0C = __sveltets_2_ensureComponent(Modal); new $$_ladoM0C({ target: __sveltets_2_any(), props: {   children:() => { return __sveltets_2_any(0); },"title":t('userNew'),"onclose":() => (adding = false),}});
     { svelteHTML.createElement("form", { "onsubmit":create,});
       { svelteHTML.createElement("div", { "class":`field`,});
         { svelteHTML.createElement("label", { "for":`nu-id`,});t('loginId'); }
         { svelteHTML.createElement("input", {          "id":`nu-id`,"type":`text`,"autocomplete":`off`,"required":true,"maxlength":64,"bind:value":loginId,});/*Ωignore_startΩ*/() => loginId = __sveltets_2_any(null);/*Ωignore_endΩ*/}
       }
       { svelteHTML.createElement("div", { "class":`field`,});
         { svelteHTML.createElement("label", { "for":`nu-pw`,});t('password'); }
         { svelteHTML.createElement("input", {            "id":`nu-pw`,"type":`password`,"autocomplete":`new-password`,"required":true,"minlength":12,"maxlength":128,"bind:value":password,});/*Ωignore_startΩ*/() => password = __sveltets_2_any(null);/*Ωignore_endΩ*/}
         { svelteHTML.createElement("p", { "class":`hint`,});t('passwordHint'); t('initialPasswordHint'); }
       }
       { svelteHTML.createElement("div", { "class":`field`,});
         { svelteHTML.createElement("label", { "for":`nu-role`,});t('fRole'); }
         { svelteHTML.createElement("select", {   "id":`nu-role`,"bind:value":role,});/*Ωignore_startΩ*/() => role = __sveltets_2_any(null);/*Ωignore_endΩ*/
             for(let [value, key] of __sveltets_2_ensureArray(Object.entries(ROLE_LABELS))){value; { svelteHTML.createElement("option", {value,});t(key); }}
         }
       }
       { svelteHTML.createElement("div", { "class":`dialog-actions`,});
         { svelteHTML.createElement("button", {     "type":`button`,"class":`btn`,"onclick":() => (adding = false),});t('cancel'); }
         { svelteHTML.createElement("button", {     "type":`submit`,"class":`btn primary`,"disabled":busy,});t('create'); }
       }
     }
   Modal}
}
};
return { props: {} as any as $$ComponentProps, exports: {}, bindings: __sveltets_$$bindings(''), slots: {}, events: {} }}
const UserList__SvelteComponent_ = __sveltets_2_fn_component($$render());
/*Ωignore_startΩ*/type UserList__SvelteComponent_ = ReturnType<typeof UserList__SvelteComponent_>;
/*Ωignore_endΩ*/export default UserList__SvelteComponent_;